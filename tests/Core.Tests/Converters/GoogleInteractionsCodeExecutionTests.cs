using System.Net;
using System.Text.Json;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleCodeExecutionTestSupport;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
public sealed class GoogleInteractionsCodeExecutionTests
{
    public static IEnumerable<object[]> CorrelationCases()
    {
        (string[] Parts, string[] Ids)[] cases =
        [
            ([CodePart("\"a\""), CodePart("\"b\""), ResultPart("\"b\""), ResultPart("\"a\"")], ["a", "b", "b", "a"]),
            ([CodePart(), ResultPart(), CodePart(), ResultPart()], ["$a", "$a", "$b", "$b"]),
            ([CodePart(), CodePart("null"), ResultPart("null"), ResultPart()], ["$a", "$b", "$a", "$b"]),
            ([CodePart("\"\""), CodePart("\"native\""), ResultPart("\"native\""), CodePart(), ResultPart(), ResultPart("\"\"")],
                ["$a", "native", "native", "$b", "$a", "$b"]),
            ([ResultPart(), CodePart(), ResultPart(), CodePart(), ResultPart("\"orphan-native\"")], ["$a", "$b", "$b", "$c", "orphan-native"]),
            ([ResultPart(), ResultPart("\"\""), CodePart("null")], ["$a", "$b", "$c"]),
            ([CodePart("\"native\""), ResultPart(), ResultPart("\"native\"")], ["native", "$a", "native"]),
            ([CodePart(), ResultPart("\"orphan\""), CodePart("\"later\""), ResultPart()], ["$a", "orphan", "later", "$a"]),
            ([CodePart("\"  東京 🙂  \""), ResultPart("\"  東京 🙂  \"")], ["  東京 🙂  ", "  東京 🙂  "])
        ];
        foreach ((string[] parts, string[] ids) in cases)
        foreach (string mode in new[] { "response", "one-event", "separate-events" })
        {
            yield return [parts, ids, mode];
        }
    }

    public static IEnumerable<object[]> PayloadCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string outcome in new[] { "omitted", "null", "\"OUTCOME_OK\"", "\"OUTCOME_FAILED\"", "\"OUTCOME_DEADLINE_EXCEEDED\"", "\"OUTCOME_UNSPECIFIED\"", "\"FUTURE_OUTCOME\"" })
        foreach (string output in new[] { "omitted", "null", "\"\"", "\" \\n\\t\"", JsonSerializer.Serialize(Output) })
        {
            yield return [streaming, outcome, output];
        }
    }

    public static IEnumerable<object[]> CodeCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string code in new[] { "omitted", "null", "\"\"", JsonSerializer.Serialize(Code) })
        foreach (string language in new[] { "omitted", "null", "\"PYTHON\"", "\"LANGUAGE_UNSPECIFIED\"", "\"FUTURE_LANGUAGE\"" })
        {
            yield return [streaming, code, language];
        }
    }

    public static IEnumerable<object?[]> MalformedMetadata()
    {
        foreach (bool call in new[] { false, true })
        foreach (string value in new[] { "null", "[]", "1", "true", "\"json text\"", "{\"id\":1}", "{\"unexpected\":true}", "{\"id\":\"a\",\"id\":\"b\"}" })
        foreach (bool streaming in new[] { false, true })
        {
            yield return [call, value, streaming];
        }

        foreach (string value in new[] { "{}", "{\"code\":null}", "{\"code\":1}", "{\"code\":\"x\",\"language\":false}" })
        {
            yield return [true, value, false];
        }

        foreach (string value in new[] { "{\"outcome\":false}", "{\"output\":42}" })
        {
            yield return [false, value, false];
        }
    }

    [TestMethod]
    [DynamicData(nameof(CorrelationCases))]
    public async Task CallsAndResults_PreserveNativeIdsAndInvocationFifo(string[] parts, string[] expectedIds, string mode)
    {
        bool streaming = mode != "response";
        string[] events = mode == "separate-events"
            ? parts.Select((p, i) => Event([p], i == parts.Length - 1 ? "STOP" : null)).ToArray()
            : [Event(parts)];
        using ScriptedHttpHandler handler = Handler(streaming, events);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        Dictionary<string, string> generated = [];
        foreach (ChatResponse response in captured.Responses)
        {
            AIContent[] hosted = Hosted(response);
            Assert.HasCount(parts.Length, hosted);
            for (int i = 0; i < hosted.Length; i++)
            {
                string id = Id(hosted[i]);
                string expected = expectedIds[i];
                if (expected.StartsWith('$'))
                {
                    Assert.IsTrue(Guid.TryParse(id, out _));
                    if (generated.TryGetValue(expected, out string? prior))
                    {
                        Assert.AreEqual(prior, id);
                    }
                    else
                    {
                        Assert.IsFalse(generated.Values.Contains(id));
                        generated.Add(expected, id);
                    }
                }
                else
                {
                    Assert.AreEqual(expected, id);
                }

                AssertPayload(hosted[i]);
                Assert.IsTrue(JsonElement.DeepEquals(PayloadJson(JsonSerializer.Deserialize<Part>(parts[i])), PayloadJson(hosted[i].RawRepresentation)),
                    "The SDK's native part must retain the supplied hosted payload.");
            }
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
            AIContent[] emitted = captured.Updates.SelectMany(u => u.Contents)
                .Where(c => c is CodeInterpreterToolCallContent or CodeInterpreterToolResultContent).ToArray();
            foreach (ChatResponse response in captured.Responses)
            {
                for (int i = 0; i < emitted.Length; i++)
                {
                    Assert.AreSame(emitted[i], Hosted(response)[i]);
                }
            }
        }
    }

    [TestMethod]
    [DynamicData(nameof(PayloadCases))]
    public async Task SuppliedResult_RetainsEveryOutcomeAndOutputAndReplaysAfterJson(bool streaming, string outcome, string output)
    {
        string initial = Event([ResultPart("null", outcome, output, Signature)]);
        using ScriptedHttpHandler handler = ReplayHandler(streaming, initial);
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            CodeInterpreterToolResultContent result = (CodeInterpreterToolResultContent)Hosted(response).Single();
            AssertPayload(result);
            CodeExecutionResult native = ((Part)result.RawRepresentation!).CodeExecutionResult!;
            Assert.AreEqual(outcome == "omitted" ? null : JsonSerializer.Deserialize<string>(outcome), native.Outcome?.ToString());
            Assert.AreEqual(output == "omitted" ? null : JsonSerializer.Deserialize<string>(output), native.Output);
            Assert.AreEqual(Signature, response.Messages.Single().Contents.OfType<TextReasoningContent>().Single().ProtectedData);
            await Send(client, streaming, response.Messages);
            JsonElement[] originalParts = ModelParts(handler.Requests[^1].Body!);
            ChatResponse restored = Restore(response);
            AssertSameTranscript(response.Messages.Single(), restored.Messages.Single(), restored: true);
            await Send(client, streaming, restored.Messages);
            AssertWireEqual(originalParts, ModelParts(handler.Requests[^1].Body!));
            Assert.IsFalse(handler.Requests[^1].Body!.Contains(result.CallId, StringComparison.Ordinal));
            Assert.HasCount(1, originalParts);
            Assert.AreEqual(Signature, originalParts[0].GetProperty("thoughtSignature").GetString());
            JsonElement payload = originalParts[0].GetProperty("codeExecutionResult");
            if (native.Output is null)
            {
                Assert.IsFalse(payload.TryGetProperty("output", out _));
            }
            else
            {
                Assert.AreEqual(native.Output, payload.GetProperty("output").GetString());
            }
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }
    }

    [TestMethod]
    [DynamicData(nameof(CodeCases))]
    public async Task ExecutableCode_RequiresCodeAndRetainsLanguageSourceAndSignature(bool streaming, string code, string language)
    {
        using ScriptedHttpHandler handler = ReplayHandler(streaming, Event([CodePart("\"native\"", code, language, Signature)]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            if (code is "omitted" or "null")
            {
                Assert.IsEmpty(Hosted(response));
                Assert.AreEqual(Signature, response.Messages.Single().Contents.OfType<TextReasoningContent>().Single().ProtectedData);
                continue;
            }

            AIContent call = Hosted(response).Single();
            Assert.AreEqual("native", Id(call));
            AssertPayload(call);
            await Send(client, streaming, response.Messages);
            JsonElement[] originalParts = ModelParts(handler.Requests[^1].Body!);
            ChatResponse restored = Restore(response);
            AssertSameTranscript(response.Messages.Single(), restored.Messages.Single(), restored: true);
            await Send(client, streaming, restored.Messages);
            AssertWireEqual(originalParts, ModelParts(handler.Requests[^1].Body!));
        }
    }

    [TestMethod]
    public async Task AggregationAndJsonUpdates_RetainTranscriptWithoutMutatingDeliveredUpdates()
    {
        using ScriptedHttpHandler handler = Handler(true, Transcript.Select((p, i) => Event([p], i == Transcript.Length - 1 ? "STOP" : null)).ToArray());
        using GoogleInteractionsChatClient client = ChatClient(handler);
        List<ChatResponseUpdate> updates = [];
        List<string> snapshots = [];
        List<AIContent[]> contents = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")]))
        {
            for (int i = 0; i < updates.Count; i++)
            {
                Assert.AreEqual(snapshots[i], JsonSerializer.Serialize(updates[i]));
            }

            updates.Add(update);
            snapshots.Add(JsonSerializer.Serialize(update));
            contents.Add(update.Contents.ToArray());
        }

        ChatResponse standard = updates.ToChatResponse(), exact = updates.ToChatResponseWithRawRepresentation();
        Assert.HasCount(9, Hosted(exact));
        AssertSameTranscript(exact.Messages.Single(), standard.Messages.Single());
        AssertSameTranscript(exact.Messages.Single(), Restore(updates).ToChatResponseWithRawRepresentation().Messages.Single(), restored: true);
        AssertSameTranscript(exact.Messages.Single(), Restore(updates).ToChatResponse().Messages.Single(), restored: true);
        for (int i = 0; i < updates.Count; i++)
        {
            Assert.AreEqual(snapshots[i], JsonSerializer.Serialize(updates[i]));
            CollectionAssert.AreEqual(contents[i], updates[i].Contents.ToArray());
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RepeatedInvocations_IsolateUnmatchedCalls(bool streaming)
    {
        Queue<HttpResponseMessage> replies = new([
            Reply(streaming, Event([CodePart()])), Reply(streaming, Event([ResultPart()])),
            Reply(streaming, Event([CodePart(), ResultPart()]))
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        AIContent first = Hosted((await Capture(client, streaming)).Responses[^1]).Single();
        AIContent orphan = Hosted((await Capture(client, streaming)).Responses[^1]).Single();
        AIContent[] paired = Hosted((await Capture(client, streaming)).Responses[^1]);
        Assert.AreNotEqual(Id(first), Id(orphan));
        Assert.AreNotEqual(Id(orphan), Id(paired[0]));
        Assert.AreNotEqual(Id(first), Id(paired[0]));
        Assert.AreEqual(Id(paired[0]), Id(paired[1]));
    }

    [TestMethod]
    [DataRow("explicit")]
    [DataRow("eof")]
    [DataRow("read")]
    [DataRow("response")]
    public async Task SdkContinuationAndRecovery_RetainPendingFifo(string recovery)
    {
        using ControlledAnthropicSseStream body = new();
        string first = Event([CodePart(), CodePart("\"identified\"")], recovery is "explicit" or "response" ? "CONTINUATION" : null, "Y2hlY2twb2ludA==");
        string second = Event([ResultPart("\"identified\""), ResultPart()]);
        body.Append(Sse(first));
        if (recovery == "read")
        {
            body.Fail(new IOException("recoverable read"));
        }
        else
        {
            body.Complete();
        }

        Queue<HttpResponseMessage> replies = recovery == "response"
            ? new Queue<HttpResponseMessage>([ScriptedHttpHandler.JsonResponse(first), ScriptedHttpHandler.JsonResponse(second)])
            : new Queue<HttpResponseMessage>([new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }, EventStream(second)]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(replies.Dequeue()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, recovery != "response");
        AIContent[] hosted = Hosted(captured.Responses[^1]);
        Assert.HasCount(4, hosted);
        Assert.AreEqual("identified", Id(hosted[1]));
        Assert.AreEqual("identified", Id(hosted[2]));
        Assert.AreEqual(Id(hosted[0]), Id(hosted[3]));
        if (recovery != "response")
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }

        Assert.HasCount(2, handler.Requests);
        Assert.AreEqual("Y2hlY2twb2ludA==", JsonDocument.Parse(handler.Requests[1].Body!).RootElement.GetProperty("continuationToken").GetString());
    }

    [TestMethod]
    [DynamicData(nameof(MalformedMetadata))]
    public async Task MalformedReplayMetadata_FailsLocallyWithKeyAndCallId(bool call, string json, bool streaming)
    {
        string key = call ? CallKey : ResultKey;
        AIContent content = call ? new CodeInterpreterToolCallContent("internal-id") : new CodeInterpreterToolResultContent("internal-id");
        content.AdditionalProperties = new AdditionalPropertiesDictionary { [key] = JsonElement.Parse(json) };
        using ScriptedHttpHandler handler = Handler(false, Event([]));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(() => Send(client, streaming, [new ChatMessage(ChatRole.Assistant, [content])]));
        Assert.AreEqual("messages", exception.ParamName);
        StringAssert.Contains(exception.Message, key);
        StringAssert.Contains(exception.Message, "internal-id");
        Assert.IsEmpty(handler.Requests);
    }

    [TestMethod]
    public void Replay_PrefersNativePartsAndAcceptsSdkMetadataWithoutLeakingCorrelationIds()
    {
        Part nativeCall = new() { ExecutableCode = new ExecutableCode { Code = Code, Language = Language.Python, Id = "native" } };
        Part nativeResult = new() { CodeExecutionResult = new CodeExecutionResult { Outcome = Outcome.OutcomeOk } };
        CodeInterpreterToolCallContent call = new("internal-call") { RawRepresentation = nativeCall, AdditionalProperties = new AdditionalPropertiesDictionary { [CallKey] = false } };
        CodeInterpreterToolResultContent result = new("internal-result") { RawRepresentation = nativeResult, AdditionalProperties = new AdditionalPropertiesDictionary { [ResultKey] = false } };
        (List<Content> contents, _) = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Hydrogen, [new ChatMessage(ChatRole.Assistant, [call, result])], null);
        Assert.AreSame(nativeCall, contents.Single().Parts![0]);
        Assert.AreSame(nativeResult, contents.Single().Parts![1]);
        call.RawRepresentation = null;
        result.RawRepresentation = null;
        call.AdditionalProperties[CallKey] = nativeCall.ExecutableCode;
        result.AdditionalProperties[ResultKey] = nativeResult.CodeExecutionResult;
        (contents, _) = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Hydrogen, [new ChatMessage(ChatRole.Assistant, [call, result])], null);
        Assert.AreSame(nativeCall.ExecutableCode, contents.Single().Parts![0].ExecutableCode);
        Assert.AreSame(nativeResult.CodeExecutionResult, contents.Single().Parts![1].CodeExecutionResult);
        Assert.IsFalse(JsonSerializer.Serialize(contents).Contains("internal-", StringComparison.Ordinal));

        call.AdditionalProperties[CallKey] = new Dictionary<string, object?> { ["code"] = Code, ["language"] = "FUTURE_LANGUAGE", ["id"] = "" };
        result.AdditionalProperties[ResultKey] = new Dictionary<string, object?>();
        (contents, _) = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Hydrogen, [new ChatMessage(ChatRole.Assistant, [call, result])], null);
        Assert.AreEqual("", contents.Single().Parts![0].ExecutableCode!.Id);
        Assert.AreEqual(Code, contents.Single().Parts![0].ExecutableCode!.Code);
        Assert.AreEqual("FUTURE_LANGUAGE", contents.Single().Parts![0].ExecutableCode!.Language!.ToString());
        Assert.IsNotNull(contents.Single().Parts![1].CodeExecutionResult);
        Assert.IsNull(contents.Single().Parts![1].CodeExecutionResult!.Output);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void InvalidSdkMetadata_FailsLocallyWithKeyAndCallId(bool call)
    {
        string key = call ? CallKey : ResultKey;
        AIContent content = call ? new CodeInterpreterToolCallContent("internal-id") : new CodeInterpreterToolResultContent("internal-id");
        content.AdditionalProperties = new AdditionalPropertiesDictionary { [key] = new ExecutableCode() };
        ArgumentException exception = Assert.ThrowsExactly<ArgumentException>(() => GoogleInteractionsConverter.CreateRequest(
            ModelRegistry.Google.Gemini4Hydrogen, [new ChatMessage(ChatRole.Assistant, [content])], null));
        Assert.AreEqual("messages", exception.ParamName);
        StringAssert.Contains(exception.Message, key);
        StringAssert.Contains(exception.Message, "internal-id");
    }

    [TestMethod]
    public void UnmarkedHostedContent_RetainsExistingConversionBehavior()
    {
        (List<Content> contents, _) = GoogleInteractionsConverter.CreateRequest(ModelRegistry.Google.Gemini4Hydrogen,
            [new ChatMessage(ChatRole.Assistant, [new CodeInterpreterToolCallContent("foreign"), new CodeInterpreterToolResultContent("foreign")]), new ChatMessage(ChatRole.User, "question")], null);
        Assert.HasCount(1, contents);
        Assert.AreEqual("question", contents.Single().Parts!.Single().Text);
    }

    [TestMethod]
    [DataRow("eof")]
    [DataRow("read")]
    [DataRow("cancel")]
    [DataRow("dispose")]
    public async Task UnsuccessfulStream_DeliversHostedContentWithoutTerminalUpdate(string termination)
    {
        using ControlledAnthropicSseStream body = new();
        body.Append(Sse(Event([CodePart(), ResultPart(outcome: "\"OUTCOME_FAILED\"")], termination == "eof" ? null : "STOP")));
        if (termination == "eof")
        {
            body.Complete();
        }

        IOException readFailure = new("failed read");
        if (termination == "read")
        {
            body.Fail(readFailure);
        }

        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        using CancellationTokenSource cancellation = new();
        await using IAsyncEnumerator<ChatResponseUpdate> iterator = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "question")], cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.IsTrue(await iterator.MoveNextAsync());
        Assert.HasCount(2, iterator.Current.Contents);
        Assert.AreEqual(Id(iterator.Current.Contents[0]), Id(iterator.Current.Contents[1]));
        Assert.IsNull(iterator.Current.FinishReason);
        Assert.IsFalse(iterator.Current.Contents.Any(c => c is UsageContent));
        ChatResponseUpdate deliveredUpdate = iterator.Current;
        string delivered = JsonSerializer.Serialize(deliveredUpdate);
        if (termination != "dispose")
        {
            if (termination == "cancel")
            {
                cancellation.Cancel();
            }

            Exception exception = await Assert.ThrowsAsync<Exception>(async () => await iterator.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            if (termination == "eof")
            {
                Assert.IsInstanceOfType<SimulacrumChatException>(exception);
            }

            if (termination == "cancel")
            {
                Assert.IsInstanceOfType<OperationCanceledException>(exception);
            }

            if (termination == "read")
            {
                Assert.AreSame(readFailure, exception);
            }
        }

        Assert.AreEqual(delivered, JsonSerializer.Serialize(deliveredUpdate));
        await iterator.DisposeAsync();
        Assert.IsTrue(body.Disposed);
    }

    internal static void AssertWireEqual(JsonElement[] expected, JsonElement[] actual)
    {
        Assert.HasCount(expected.Length, actual);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.IsTrue(JsonElement.DeepEquals(expected[i], actual[i]), $"Hosted part {i} changed during replay.");
        }
    }

    private static ScriptedHttpHandler ReplayHandler(bool streaming, params string[] initial)
    {
        int request = 0;
        return new ScriptedHttpHandler((_, _) => Task.FromResult(++request == 1 ? Reply(streaming, initial) : Reply(streaming, Event([TextPart("ok")]))));
    }

    private static HttpResponseMessage Reply(bool streaming, params string[] events)
        => streaming ? EventStream(events) : ScriptedHttpHandler.JsonResponse(events.Single());

    private static async Task Send(IChatClient client, bool streaming, IEnumerable<ChatMessage> messages)
    {
        ChatMessage[] history = [new(ChatRole.User, "question"), .. messages, new(ChatRole.User, "follow up")];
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