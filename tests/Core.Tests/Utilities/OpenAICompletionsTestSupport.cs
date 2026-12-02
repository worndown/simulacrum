using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.OpenAI.Completions;

namespace Simulacrum.AI.Tests.Utilities;

internal static class OpenAICompletionsTestSupport
{
    internal const string Usage = """
        {"prompt_tokens":10,"completion_tokens":2,"total_tokens":12,
         "prompt_tokens_details":{"cached_tokens":3},"completion_tokens_details":{"reasoning_tokens":1}}
        """;
    internal const string ToolCall = """
        [{"index":0,"id":"call1","type":"function","function":{"name":"echo","arguments":"{\"value\":42}"}}]
        """;
    internal const string Done = "data: [DONE]\n\n";
    internal static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    internal static OpenAICompletionsChatClient Client(HttpClient http)
        => new(new OpenAIClient(new ApiKeyCredential("test-key"),
            new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http), RetryPolicy = new ClientRetryPolicy(0) })
            .GetChatClient(ModelRegistry.OpenAI.Gpt61Sol.Id), ModelRegistry.OpenAI.Gpt61Sol);

    internal static string Chunk(string? refusal = null, string? text = null, string? reasoning = null,
        string? finishReason = null, string? toolCalls = null)
    {
        Dictionary<string, object?> delta = new() { ["role"] = "assistant", ["content"] = text, ["refusal"] = refusal };
        if (reasoning is not null) delta["reasoning_content"] = reasoning;
        if (toolCalls is not null) delta["tool_calls"] = JsonElement.Parse(toolCalls);
        return $$"""
            {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model",
             "choices":[{"index":0,"delta":{{JsonSerializer.Serialize(delta)}},"finish_reason":{{JsonSerializer.Serialize(finishReason)}}}]}
            """;
    }

    internal static string UsageChunk() => $$"""
        {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[],"usage":{{Usage}}}
        """;

    internal static string Completion(string text = "ok", string? refusal = null, string finishReason = "stop") => $$"""
        {"id":"chat1","object":"chat.completion","created":1700000000,"model":"test-model",
         "choices":[{"index":0,"message":{"role":"assistant","content":{{JsonSerializer.Serialize(text)}},"refusal":{{JsonSerializer.Serialize(refusal)}}},"finish_reason":{{JsonSerializer.Serialize(finishReason)}}}],"usage":{{Usage}}}
        """;

    internal static string CompleteStream(string text = "ok")
        => Sse(Chunk(text: text), Chunk(finishReason: "stop"), UsageChunk()) + Done;

    internal static string RefusalStream(string? text = null, params string?[] fragments)
        => Sse([.. fragments.Select(fragment => Chunk(refusal: fragment)),
            Chunk(text: text, finishReason: "stop"), UsageChunk()]) + Done;

    internal static string Sse(params string[] chunks)
        => string.Concat(chunks.Select(json => $"data: {JsonSerializer.Serialize(JsonElement.Parse(json))}\n\n"));

    internal static HttpResponseMessage SseResponse(string sse)
        => new(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };

    internal static HttpResponseMessage StreamResponse(Stream body)
        => new(HttpStatusCode.OK) { Content = new TrackingSseContent(body) };

    internal static async Task Collect(IAsyncEnumerable<ChatResponseUpdate> stream, List<ChatResponseUpdate> updates)
    {
        await foreach (ChatResponseUpdate update in stream) updates.Add(update);
    }

    internal static void AssertRefusal(ErrorContent error, string expected)
    {
        Assert.AreEqual(expected, error.Message);
        Assert.AreEqual("Refusal", error.ErrorCode);
        Assert.IsNull(error.RawRepresentation);
    }

    internal static void AssertUsage(UsageDetails? usage, bool populated = true)
    {
        Assert.IsNotNull(usage);
        Assert.AreEqual(populated ? 10L : (long?)null, usage.InputTokenCount);
        Assert.AreEqual(populated ? 2L : (long?)null, usage.OutputTokenCount);
        Assert.AreEqual(populated ? 12L : (long?)null, usage.TotalTokenCount);
        Assert.AreEqual(populated ? 3L : (long?)null, usage.CachedInputTokenCount);
        Assert.AreEqual(populated ? 1L : (long?)null, usage.ReasoningTokenCount);
    }
}
