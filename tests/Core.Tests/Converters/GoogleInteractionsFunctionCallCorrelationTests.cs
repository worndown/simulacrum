using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
public sealed class GoogleInteractionsFunctionCallCorrelationTests
{
    public static IEnumerable<object?[]> NativeIdCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool restore in new[] { false, true })
        foreach (string id in new[] { "omitted", "null", "\"\"", "\"provider-id\"" })
        {
            yield return [streaming, restore, id];
        }
    }

    public static IEnumerable<object[]> InvalidHistories()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string kind in new[] { "empty", "duplicate", "native", "unmatched", "consumed", "before-call" })
        {
            yield return [streaming, kind];
        }
    }

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, false, true)]
    [DataRow(true, true, true)]
    public async Task IdlessFunctions_ReplayEachResultUnderItsOwnName(bool streaming, bool reverse, bool restore)
    {
        string initial = Envelope(FunctionCandidate("STOP", FunctionPart("first"), FunctionPart("second")));
        using ScriptedHttpHandler handler = ReplayHandler(streaming, initial);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);

        foreach (ChatResponse original in captured.Responses)
        {
            ChatResponse response = restore ? Restore(original) : original;
            FunctionCallContent[] calls = Calls(response);
            FunctionCallContent[] ordered = reverse ? calls.Reverse().ToArray() : calls;
            await Send(client, streaming, History(response, ordered));
            using JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!);
            JsonElement[] results = Parts(request).Where(part => part.TryGetProperty("functionResponse", out _))
                .Select(part => part.GetProperty("functionResponse")).ToArray();
            CollectionAssert.AreEqual(ordered.Select(call => call.Name).ToArray(),
                results.Select(result => result.GetProperty("name").GetString()).ToArray());
            for (int i = 0; i < results.Length; i++)
            {
                AssertProviderId(results[i], null);
                Assert.AreEqual("result:" + ordered[i].Name, results[i].GetProperty("response").GetProperty("result").GetString());
            }

            AssertDistinctCalls(calls);
        }
    }

    [TestMethod]
    [DynamicData(nameof(NativeIdCases))]
    public async Task NativeIds_RetainPresenceMetadataArgumentsAndSignatures(bool streaming, bool restore, string id)
    {
        string? providerId = id == "omitted" ? null : JsonSerializer.Deserialize<string>(id);
        string secondId = providerId == "provider-id" ? "\"provider-id-2\"" : id;
        string initial = Envelope(FunctionCandidate("STOP", FunctionPart("lookup", id), FunctionPart("lookup", secondId)));
        using ScriptedHttpHandler handler = ReplayHandler(streaming, initial);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        FunctionCallContent[] emitted = streaming
            ? captured.Updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>().ToArray()
            : Calls(captured.Responses.Single());
        AssertDistinctCalls(emitted);
        StreamingFunctionCallAccumulator accumulator = new();
        foreach (ChatResponseUpdate update in captured.Updates)
        {
            accumulator.Add(update);
        }

        if (streaming)
        {
            CollectionAssert.AreEqual(emitted, accumulator.Calls.ToArray());
        }

        foreach (ChatResponse original in captured.Responses)
        {
            FunctionCallContent[] aggregated = Calls(original);
            for (int i = 0; i < aggregated.Length; i++)
            {
                Assert.AreSame(emitted[i], aggregated[i]);
                Assert.AreSame(emitted[i].AdditionalProperties, aggregated[i].AdditionalProperties);
                Assert.AreSame(emitted[i].Arguments, aggregated[i].Arguments);
                Assert.AreSame(emitted[i].RawRepresentation, aggregated[i].RawRepresentation);
            }

            ChatResponse response = restore ? Restore(original) : original;
            FunctionCallContent[] calls = Calls(response);
            for (int i = 0; i < calls.Length; i++)
            {
                string? expectedId = i == 0 ? providerId : providerId == "provider-id" ? "provider-id-2" : providerId;
                Assert.AreEqual(emitted[i].CallId, calls[i].CallId);
                Assert.IsNotNull(calls[i].AdditionalProperties);
                Assert.IsTrue(calls[i].AdditionalProperties!.ContainsKey(FunctionCallIdKey));
                Assert.AreEqual(JsonSerializer.Serialize(expectedId), JsonSerializer.Serialize(calls[i].AdditionalProperties![FunctionCallIdKey]));
                Assert.AreEqual("東京", JsonSerializer.SerializeToElement(calls[i].Arguments).GetProperty("value").GetString());
                Assert.AreEqual(2, JsonSerializer.SerializeToElement(calls[i].Arguments).GetProperty("count").GetInt32());
                Assert.IsTrue(JsonSerializer.SerializeToElement(calls[i].Arguments).GetProperty("nested").GetProperty("enabled").GetBoolean());
                if (restore)
                {
                    Assert.IsNull(calls[i].RawRepresentation);
                }
                else
                {
                    Part native = (Part)calls[i].RawRepresentation!;
                    Assert.AreEqual(expectedId, native.FunctionCall!.Id);
                    Assert.AreEqual("c2lnbmF0dXJl", Convert.ToBase64String(native.ThoughtSignature!));
                    Assert.AreNotSame<object>(native.FunctionCall.Args!, calls[i].Arguments!);
                }

                if (string.IsNullOrEmpty(expectedId))
                {
                    Assert.IsTrue(Guid.TryParse(calls[i].CallId, out _));
                }
                else
                {
                    Assert.AreEqual(expectedId, calls[i].CallId);
                }
            }

            await Send(client, streaming, History(response, calls));
            using JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!);
            JsonElement[] parts = Parts(request);
            JsonElement[] wireCalls = parts.Where(part => part.TryGetProperty("functionCall", out _)).ToArray();
            JsonElement[] wireResults = parts.Where(part => part.TryGetProperty("functionResponse", out _)).ToArray();
            for (int i = 0; i < calls.Length; i++)
            {
                string? expectedId = i == 0 ? providerId : providerId == "provider-id" ? "provider-id-2" : providerId;
                AssertProviderId(wireCalls[i].GetProperty("functionCall"), expectedId);
                AssertProviderId(wireResults[i].GetProperty("functionResponse"), expectedId);
                Assert.AreEqual("c2lnbmF0dXJl", wireCalls[i].GetProperty("thoughtSignature").GetString());
                Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(calls[i].Arguments),
                    wireCalls[i].GetProperty("functionCall").GetProperty("args")));
                if (string.IsNullOrEmpty(expectedId))
                {
                    Assert.IsFalse(handler.Requests[^1].Body!.Contains(calls[i].CallId, StringComparison.Ordinal));
                }
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SeparateStreamEvents_RepeatedNamesAndMixedIdsRemainIndependent(bool restore)
    {
        string[] events =
        [
            Envelope(FunctionCandidate(null, FunctionPart("lookup", value: "first"))),
            Envelope(FunctionCandidate(null, FunctionPart("identified", "\"native\"", "second"))),
            Envelope(FunctionCandidate("STOP", FunctionPart("lookup", "\"\"", "third")))
        ];
        using ScriptedHttpHandler handler = ReplayHandler(true, events);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse original in captured.Responses)
        {
            ChatResponse response = restore ? Restore(original) : original;
            FunctionCallContent[] calls = Calls(response);
            Assert.HasCount(3, calls);
            AssertDistinctCalls(calls);
            await Send(client, true, History(response, calls.Reverse()));
            using JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!);
            JsonElement[] results = Parts(request).Where(part => part.TryGetProperty("functionResponse", out _))
                .Select(part => part.GetProperty("functionResponse")).ToArray();
            CollectionAssert.AreEqual(new[] { "lookup", "identified", "lookup" },
                results.Select(result => result.GetProperty("name").GetString()).ToArray());
            AssertProviderId(results[0], "");
            AssertProviderId(results[1], "native");
            AssertProviderId(results[2], null);
        }
    }

    [TestMethod]
    [DataRow(false, "")]
    [DataRow(true, "")]
    [DataRow(false, "manual")]
    [DataRow(true, "manual")]
    public async Task CompletedRounds_CanReuseIdsAndRegistryIsRequestLocal(bool streaming, string id)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(TextCandidate("ok", "STOP")));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ChatMessage[] history =
        [
            new(ChatRole.Assistant, [new FunctionCallContent(id, "first", null)]),
            new(ChatRole.Tool, [new FunctionResultContent(id, "one")]),
            new(ChatRole.Assistant, [new FunctionCallContent(id, "second", null)]),
            new(ChatRole.Tool, [new FunctionResultContent(id, "two")])
        ];
        for (int repeat = 0; repeat < 2; repeat++)
        {
            await Send(client, streaming, history);
            using JsonDocument request = JsonDocument.Parse(handler.Requests[^1].Body!);
            JsonElement[] results = Parts(request).Where(part => part.TryGetProperty("functionResponse", out _))
                .Select(part => part.GetProperty("functionResponse")).ToArray();
            CollectionAssert.AreEqual(new[] { "first", "second" }, results.Select(result => result.GetProperty("name").GetString()).ToArray());
            foreach (JsonElement part in Parts(request))
            {
                if (part.TryGetProperty("functionCall", out JsonElement call))
                {
                    AssertProviderId(call, id.Length == 0 ? null : id);
                }

                if (part.TryGetProperty("functionResponse", out JsonElement result))
                {
                    AssertProviderId(result, id.Length == 0 ? null : id);
                }
            }
        }
    }

    [TestMethod]
    public void ProviderIdResolution_PrefersNativeDataThenPersistedMetadataThenManualId()
    {
        foreach (object? persisted in new object?[] { null, "", "provider", JsonElement.Parse("null"), JsonElement.Parse("\"\""), JsonElement.Parse("\"provider\"") })
        {
            FunctionCallContent call = new("internal", "lookup", null)
            {
                AdditionalProperties = new AdditionalPropertiesDictionary { [FunctionCallIdKey] = persisted }
            };
            string? expectedId = persisted is JsonElement element ? element.GetString() : (string?)persisted;
            AssertBinding(call, expectedId);
            Part native = new() { FunctionCall = new FunctionCall { Name = "lookup", Id = "native" }, ThoughtSignature = [1, 2] };
            call.RawRepresentation = native;
            AssertBinding(call, "native", native);
            native.FunctionCall.Id = null;
            AssertBinding(call, null, native);
        }
    }

    [TestMethod]
    [DynamicData(nameof(InvalidHistories))]
    public async Task AmbiguousOrUnmatchedHistory_ThrowsBeforeHttpDispatch(bool streaming, string kind)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(TextCandidate("ok", "STOP")));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        string id = kind == "empty" ? "" : "offending-id";
        FunctionCallContent first = new(id, "first", null);
        FunctionCallContent second = new(id, "second", null);
        if (kind == "native")
        {
            first.RawRepresentation = new Part { FunctionCall = new FunctionCall { Name = "first" } };
            second.RawRepresentation = new Part { FunctionCall = new FunctionCall { Name = "second" } };
        }

        ChatMessage[] history = kind switch
        {
            "empty" or "duplicate" or "native" => [new ChatMessage(ChatRole.Assistant, [first, second])],
            "unmatched" => [new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("other-id", "first", null)]), new ChatMessage(ChatRole.Tool, [new FunctionResultContent(id, "result")])],
            "consumed" => [new ChatMessage(ChatRole.Assistant, [first]), new ChatMessage(ChatRole.Tool, [new FunctionResultContent(id, "one"), new FunctionResultContent(id, "two")])],
            _ => [new ChatMessage(ChatRole.Tool, [new FunctionResultContent(id, "result")]), new ChatMessage(ChatRole.Assistant, [first])]
        };
        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => Send(client, streaming, history));
        Assert.AreEqual("messages", exception.ParamName);
        StringAssert.Contains(exception.Message, $"'{id}'");
        Assert.IsEmpty(handler.Requests);
    }

    private static void AssertBinding(FunctionCallContent call, string? expectedId, Part? native = null)
    {
        (List<Content> contents, _) = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Hydrogen,
            [new ChatMessage(ChatRole.Assistant, [call]), new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "result")])], null);
        Part replayed = contents[0].Parts!.Single();
        Assert.AreEqual(expectedId, replayed.FunctionCall!.Id);
        Assert.AreEqual(expectedId, contents[1].Parts!.Single().FunctionResponse!.Id);
        Assert.AreEqual(call.Name, contents[1].Parts!.Single().FunctionResponse!.Name);
        if (native is not null)
        {
            Assert.AreSame(native, replayed);
        }
    }

    private static void AssertDistinctCalls(FunctionCallContent[] calls)
    {
        Assert.IsTrue(calls.All(call => !string.IsNullOrEmpty(call.CallId)));
        Assert.AreEqual(calls.Length, calls.Select(call => call.CallId).Distinct(StringComparer.Ordinal).Count());
    }

    private static ScriptedHttpHandler ReplayHandler(bool streaming, params string[] initial)
    {
        int request = 0;
        string final = Envelope(TextCandidate("ok", "STOP"));
        return new ScriptedHttpHandler((_, _) => Task.FromResult(++request == 1
            ? streaming ? EventStream(initial) : ScriptedHttpHandler.JsonResponse(initial.Single())
            : streaming
                ? EventStream(final)
                : ScriptedHttpHandler.JsonResponse(final)));
    }

    private static ChatResponse Restore(ChatResponse response) => JsonSerializer.Deserialize<ChatResponse>(JsonSerializer.Serialize(response))!;
    private static FunctionCallContent[] Calls(ChatResponse response) => response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();

    private static ChatMessage[] History(ChatResponse response, IEnumerable<FunctionCallContent> ordered)
        =>
        [
            new(ChatRole.User, "question"), .. response.Messages,
            new(ChatRole.Tool, ordered.Select(call => (AIContent)new FunctionResultContent(call.CallId, "result:" + call.Name)).ToList())
        ];

    private static JsonElement[] Parts(JsonDocument request) => request.RootElement.GetProperty("contents").EnumerateArray()
        .SelectMany(content => content.GetProperty("parts").EnumerateArray()).ToArray();

    private static async Task Send(IChatClient client, bool streaming, IEnumerable<ChatMessage> history)
    {
        if (streaming)
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(history))
            {
            }
        }
        else
        {
            await client.GetResponseAsync(history);
        }
    }
}