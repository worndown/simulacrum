using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Providers.Anthropic.AnthropicTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class AnthropicStopReasonTests
{
    private const string StopReasonProperty = "anthropic.stop_reason";

    [TestMethod]
    [DataRow(false, "end_turn", "stop")]
    [DataRow(true, "end_turn", "stop")]
    [DataRow(false, "stop_sequence", "stop")]
    [DataRow(true, "stop_sequence", "stop")]
    [DataRow(false, "max_tokens", "length")]
    [DataRow(true, "max_tokens", "length")]
    [DataRow(false, "tool_use", "tool_calls")]
    [DataRow(true, "tool_use", "tool_calls")]
    [DataRow(false, "refusal", "content_filter")]
    [DataRow(true, "refusal", "content_filter")]
    [DataRow(false, "model_context_window_exceeded", "length")]
    [DataRow(true, "model_context_window_exceeded", "length")]
    [DataRow(false, "pause_turn", "pause_turn")]
    [DataRow(true, "pause_turn", "pause_turn")]
    public async Task KnownReasons_PreserveNormalizedAndNativeCompletionMetadata(
        bool streaming, string nativeReason, string finishReason)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(Stream(Delta(nativeReason)))
            : ScriptedHttpHandler.JsonResponse(Response(nativeReason))));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        if (streaming)
        {
            AssertStreamingResponse(await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget())),
                nativeReason, finishReason, before);
        }
        else
        {
            AssertResponse(await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), nativeReason, finishReason, before);
        }

        Assert.HasCount(1, handler.Requests, "Completion reasons must not trigger retries or continuation.");
        Assert.AreEqual(new Uri(Endpoint + "v1/messages"), handler.Requests[0].Uri);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task NullOrOmittedReasons_KeepNullFinishReasonAndOmitNativeMetadata(bool streaming, bool omitted)
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(Stream(Delta(null, omitted)))
            : ScriptedHttpHandler.JsonResponse(Response(null, omitted))));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        if (streaming)
        {
            AssertStreamingResponse(await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget())),
                null, null, before);
        }
        else
        {
            AssertResponse(await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), null, null, before);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task StreamWithoutReasonDeltas_UsesNullReasonAndPreservesStartUsage()
    {
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(Stream())));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        AssertStreamingResponse(await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget())),
            null, null, before, outputTokens: 11);

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UnknownReason_FallsBackToStopAndPreservesExactNativeString(bool streaming)
    {
        const string nativeReason = "provider_future_reason+/=";
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(streaming
            ? SseResponse(Stream(Delta(nativeReason)))
            : ScriptedHttpHandler.JsonResponse(Response(nativeReason))));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        if (streaming)
        {
            AssertStreamingResponse(await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget())),
                nativeReason, "stop", before);
        }
        else
        {
            AssertResponse(await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget()), nativeReason, "stop", before);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("model_context_window_exceeded", "length", false)]
    [DataRow("model_context_window_exceeded", "length", true)]
    [DataRow("pause_turn", "pause_turn", false)]
    [DataRow("pause_turn", "pause_turn", true)]
    public async Task RepeatedAndAbsentReasons_RetainLatestNonNullReason(
        string nativeReason, string finishReason, bool omitted)
    {
        string sse = Stream(Delta("end_turn", outputTokens: 20), Delta(nativeReason, outputTokens: 40),
            Delta(nativeReason, outputTokens: 40), Delta(null, omitted, outputTokens: 99));
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(sse)));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        DateTimeOffset before = DateTimeOffset.UtcNow;

        AssertStreamingResponse(await Collect(client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget())),
            nativeReason, finishReason, before);

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("model_context_window_exceeded", "length", "pause_turn", "pause_turn")]
    [DataRow("pause_turn", "pause_turn", "model_context_window_exceeded", "length")]
    public async Task ConsecutiveEnumerations_KeepReasonStateLocal(
        string firstReason, string firstFinish, string secondReason, string secondFinish)
    {
        Queue<string> streams = new([
            Stream(Delta(firstReason)), Stream(Delta(null)),
            Stream(Delta(secondReason)), Stream(Delta(null, omitted: true))
        ]);
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(SseResponse(streams.Dequeue())));
        using AnthropicMessagesChatClient client = ChatClient(handler);
        IAsyncEnumerable<ChatResponseUpdate> enumerable = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], Budget());
        DateTimeOffset before = DateTimeOffset.UtcNow;

        AssertStreamingResponse(await Collect(enumerable), firstReason, firstFinish, before);
        AssertStreamingResponse(await Collect(enumerable), null, null, before);
        AssertStreamingResponse(await Collect(enumerable), secondReason, secondFinish, before);
        AssertStreamingResponse(await Collect(enumerable), null, null, before);

        Assert.HasCount(4, handler.Requests);
        Assert.IsEmpty(streams);
    }

    private static async Task<List<ChatResponseUpdate>> Collect(IAsyncEnumerable<ChatResponseUpdate> enumerable)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in enumerable)
        {
            updates.Add(update);
        }

        return updates;
    }

    private static void AssertStreamingResponse(List<ChatResponseUpdate> updates,
        string? nativeReason, string? finishReason, DateTimeOffset before, long outputTokens = 99)
    {
        Assert.HasCount(3, updates, "Text, block completion, and terminal metadata must each be emitted once.");
        Assert.AreEqual("ok", string.Concat(updates.Select(update => update.Text)));
        ChatResponseUpdate terminal = updates[^1];
        Assert.AreEqual(ExpectedFinishReason(finishReason), terminal.FinishReason);
        AssertNativeReason(terminal.AdditionalProperties, nativeReason);
        Assert.AreEqual(ChatRole.Assistant, terminal.Role);
        Assert.HasCount(1, terminal.Contents);
        Assert.HasCount(1, updates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray());
        foreach (ChatResponseUpdate update in updates)
        {
            Assert.AreEqual("msg1", update.ResponseId);
            Assert.AreEqual("test-model", update.ModelId);
            Assert.AreEqual(terminal.CreatedAt, update.CreatedAt);
        }

        foreach (ChatResponseUpdate update in updates.Take(updates.Count - 1))
        {
            Assert.IsNull(update.FinishReason);
            AssertNativeReason(update.AdditionalProperties, null);
        }

        if (nativeReason is not null)
        {
            Assert.HasCount(1, updates.Where(update =>
                update.AdditionalProperties?.ContainsKey(StopReasonProperty) == true).ToArray());
            Assert.HasCount(1, updates.Where(update => update.FinishReason is not null).ToArray());
        }

        ChatResponse standard = updates.ToChatResponse();
        ChatResponse preserved = updates.ToChatResponseWithRawRepresentation();
        AssertResponse(standard, nativeReason, finishReason, before, outputTokens);
        AssertResponse(preserved, nativeReason, finishReason, before, outputTokens);
        Assert.AreEqual(terminal.CreatedAt, standard.CreatedAt);
        Assert.AreEqual(terminal.CreatedAt, preserved.CreatedAt);
    }

    private static void AssertResponse(ChatResponse response, string? nativeReason,
        string? finishReason, DateTimeOffset before, long outputTokens = 99)
    {
        Assert.AreEqual(ExpectedFinishReason(finishReason), response.FinishReason);
        AssertNativeReason(response.AdditionalProperties, nativeReason);
        Assert.AreEqual("ok", response.Text);
        Assert.AreEqual("msg1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.IsNotNull(response.CreatedAt);
        Assert.IsTrue(response.CreatedAt >= before && response.CreatedAt <= DateTimeOffset.UtcNow);
        Assert.IsNotNull(response.Usage);
        Assert.AreEqual(35L, response.Usage.InputTokenCount);
        Assert.AreEqual(outputTokens, response.Usage.OutputTokenCount);
        Assert.AreEqual(35 + outputTokens, response.Usage.TotalTokenCount);
        Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
        Assert.AreEqual(11L, response.Usage.ReasoningTokenCount);
        Assert.AreEqual(7L, response.Usage.AdditionalCounts!["CacheCreationInputTokens"]);
        Assert.AreEqual(3L, response.Usage.AdditionalCounts["CacheReadInputTokens"]);
        Assert.HasCount(1, response.Messages);
        Assert.AreEqual(ChatRole.Assistant, response.Messages[0].Role);
        foreach (ChatMessage message in response.Messages)
        {
            AssertNativeReason(message.AdditionalProperties, null);
            foreach (AIContent content in message.Contents)
            {
                AssertNativeReason(content.AdditionalProperties, null);
            }
        }
    }

    private static ChatFinishReason? ExpectedFinishReason(string? value) => value is null ? null : new ChatFinishReason(value);

    private static void AssertNativeReason(AdditionalPropertiesDictionary? properties, string? nativeReason)
    {
        if (nativeReason is null)
        {
            Assert.IsFalse(properties?.ContainsKey(StopReasonProperty) == true);
        }
        else
        {
            Assert.IsNotNull(properties);
            Assert.IsTrue(properties.TryGetValue(StopReasonProperty, out object? value));
            Assert.IsInstanceOfType<string>(value);
            Assert.AreEqual(nativeReason, value);
        }
    }

    private static string Response(string? reason, bool omitted = false)
    {
        JsonObject message = JsonNode.Parse(MessageResponse(CanonicalUsage))!.AsObject();
        if (omitted)
        {
            message.Remove("stop_reason");
        }
        else
        {
            message["stop_reason"] = reason;
        }

        return message.ToJsonString();
    }

    private static string Delta(string? reason, bool omitted = false, long outputTokens = 99)
    {
        JsonObject delta = new() { ["stop_sequence"] = null };
        if (!omitted)
        {
            delta["stop_reason"] = reason;
        }

        return new JsonObject
        {
            ["type"] = "message_delta", ["delta"] = delta,
            ["usage"] = new JsonObject { ["output_tokens"] = outputTokens }
        }.ToJsonString();
    }

    private static string Stream(params string[] deltas)
    {
        List<string> events =
        [
            $$$"""{"type":"message_start","message":{"id":"msg1","type":"message","role":"assistant","model":"test-model","content":[],"stop_reason":null,"stop_sequence":null,"usage":{{{CanonicalStartUsage}}}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"ok"}}""",
            """{"type":"content_block_stop","index":0}"""
        ];
        events.AddRange(deltas);
        events.Add("""{"type":"message_stop"}""");
        return string.Concat(events.Select(json =>
        {
            JsonElement value = JsonElement.Parse(json);
            return $"event: {value.GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(value)}\n\n";
        }));
    }
}