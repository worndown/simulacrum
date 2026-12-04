using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using Simulacrum.AI.Clients.OpenAI.Completions;

namespace Simulacrum.AI.Core.Tests.Utilities;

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
        if (reasoning is not null)
        {
            delta["reasoning_content"] = reasoning;
        }

        if (toolCalls is not null)
        {
            delta["tool_calls"] = JsonElement.Parse(toolCalls);
        }

        return $$"""
                 {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model",
                  "choices":[{"index":0,"delta":{{JsonSerializer.Serialize(delta)}},"finish_reason":{{JsonSerializer.Serialize(finishReason)}}}]}
                 """;
    }

    internal static string UsageChunk() => $$"""
                                             {"id":"chat1","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[],"usage":{{Usage}}}
                                             """;

    internal static string Completion(string text = "ok", string? refusal = null, string finishReason = "stop",
        string? toolCalls = null, string? reasoning = null, bool includeUsage = true, string? annotations = null)
    {
        Dictionary<string, object?> message = new() { ["role"] = "assistant", ["content"] = text, ["refusal"] = refusal };
        if (toolCalls is not null)
        {
            message["tool_calls"] = JsonElement.Parse(toolCalls);
        }

        if (reasoning is not null)
        {
            message["reasoning_content"] = reasoning;
        }

        if (annotations is not null)
        {
            message["annotations"] = JsonElement.Parse(annotations);
        }

        Dictionary<string, object?> completion = new()
        {
            ["id"] = "chat1", ["object"] = "chat.completion", ["created"] = 1700000000, ["model"] = "test-model",
            ["choices"] = new[] { new { index = 0, message, finish_reason = finishReason } }
        };
        if (includeUsage)
        {
            completion["usage"] = JsonElement.Parse(Usage);
        }

        return JsonSerializer.Serialize(completion);
    }

    internal static string CompleteStream(string text = "ok")
        => Sse(Chunk(text: text), Chunk(finishReason: "stop"), UsageChunk()) + Done;

    internal static string ToolFragment(int index = 0, string? id = null, string? name = null, string? arguments = null)
    {
        Dictionary<string, object?> function = [];
        if (name is not null)
        {
            function["name"] = name;
        }

        if (arguments is not null)
        {
            function["arguments"] = arguments;
        }

        Dictionary<string, object?> call = new() { ["index"] = index, ["type"] = "function", ["function"] = function };
        if (id is not null)
        {
            call["id"] = id;
        }

        return JsonSerializer.Serialize(new[] { call });
    }

    internal static string ToolStream(string finishReason = "stop", string? arguments = "{}", string? text = "checking")
        => Sse(Chunk(text: text, reasoning: "thinking", toolCalls: ToolFragment(id: "call1", name: "lookup", arguments: arguments)),
            Chunk(finishReason: finishReason), UsageChunk()) + Done;

    internal static string RefusalStream(string? text = null, params string?[] fragments)
        => Sse([
            .. fragments.Select(fragment => Chunk(refusal: fragment)),
            Chunk(text: text, finishReason: "stop"), UsageChunk()
        ]) + Done;

    internal static string Sse(params string[] chunks)
        => string.Concat(chunks.Select(json => $"data: {JsonSerializer.Serialize(JsonElement.Parse(json))}\n\n"));

    internal static HttpResponseMessage SseResponse(string sse)
        => new(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };

    internal static HttpResponseMessage StreamResponse(Stream body)
        => new(HttpStatusCode.OK) { Content = new TrackingSseContent(body) };

    internal static async Task Collect(IAsyncEnumerable<ChatResponseUpdate> stream, List<ChatResponseUpdate> updates)
    {
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
        }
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

    internal static void AssertDiagnostic(ErrorContent error, int index, string? id, string? name, string arguments,
        ChatToolCall? originalNative = null)
    {
        Assert.AreEqual("Function call could not be finalized.", error.Message);
        Assert.AreEqual("openai_completions_function_call_unusable", error.ErrorCode);
        Assert.IsNotNull(error.AdditionalProperties);
        Assert.HasCount(4, error.AdditionalProperties);
        Assert.AreEqual(index, error.AdditionalProperties["openai.completions.tool_call_index"]);
        Assert.AreEqual(id, error.AdditionalProperties["openai.completions.call_id"]);
        Assert.AreEqual(name, error.AdditionalProperties["openai.completions.function_name"]);
        Assert.AreEqual(arguments, error.AdditionalProperties["openai.completions.function_arguments"]);
        if (originalNative is not null || (id is not null && !string.IsNullOrEmpty(name)))
        {
            Assert.IsInstanceOfType<ChatToolCall>(error.RawRepresentation);
            ChatToolCall native = (ChatToolCall)error.RawRepresentation;
            if (originalNative is not null)
            {
                Assert.AreSame(originalNative, native);
            }

            Assert.AreEqual(id, native.Id);
            Assert.AreEqual(name, native.FunctionName);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(arguments), native.FunctionArguments?.ToArray() ?? []);
        }
        else
        {
            Assert.IsInstanceOfType<StreamingToolCallsBuilder.ToolCallSnapshot>(error.RawRepresentation);
            StreamingToolCallsBuilder.ToolCallSnapshot snapshot = (StreamingToolCallsBuilder.ToolCallSnapshot)error.RawRepresentation;
            Assert.AreEqual(index, snapshot.Index);
            Assert.AreEqual(id, snapshot.CallId);
            Assert.AreEqual(name, snapshot.FunctionName);
            CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(arguments), snapshot.FunctionArguments.ToArray());
        }
    }
}