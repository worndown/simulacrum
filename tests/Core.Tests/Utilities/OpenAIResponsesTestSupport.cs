using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.OpenAI.Responses;

#pragma warning disable OPENAI001

namespace Simulacrum.AI.Tests.Utilities;

internal static class OpenAIResponsesTestSupport
{
    internal const string ErrorCodeKey = "openai.responses.error_code";
    internal const string ErrorMessageKey = "openai.responses.error_message";
    internal const string FailureMessage = "OpenAI Responses provider reported a failure.";
    internal const string FunctionCall = """
        {"type":"function_call","id":"fc1","call_id":"call1","name":"echo","arguments":"{}","status":"completed"}
        """;
    private const string Usage = """
        {"input_tokens":10,"output_tokens":2,"total_tokens":12,"input_tokens_details":{"cached_tokens":0},"output_tokens_details":{"reasoning_tokens":1}}
        """;

    internal static OpenAIResponsesChatClient Client(HttpClient http)
        => new(new OpenAIClient(new ApiKeyCredential("test-key"),
            new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http), RetryPolicy = new ClientRetryPolicy(0) })
            .GetResponsesClient(), ModelRegistry.OpenAI.Gpt61Sol);

    internal static string Error(string? code = "server_error", string? message = "Generation failed.")
    {
        Dictionary<string, string> details = [];
        if (code is not null) details["code"] = code;
        if (message is not null) details["message"] = message;
        return JsonSerializer.Serialize(details);
    }

    internal static string Envelope(string? status = "completed", string? error = null, string output = "[]", bool nullUsage = false)
        => $$"""
            {"id":"resp1","object":"response","created_at":1700000000,"status":{{JsonSerializer.Serialize(status)}},
             "model":"test-model","error":{{error ?? "null"}},"output":{{output}},"usage":{{(nullUsage ? "null" : Usage)}}}
            """;

    internal static string TextItem(string text) => $$"""
        {"type":"message","id":"msg1","role":"assistant","status":"completed",
         "content":[{"type":"output_text","text":{{JsonSerializer.Serialize(text)}},"annotations":[]}]}
        """;

    internal static string ResponseEvent(string type, string? response)
        => $$"""{"type":{{JsonSerializer.Serialize(type)}},"sequence_number":10,"response":{{response ?? "null"}}}""";

    internal static string ErrorEvent(string? code = "server_error", string? message = "Generation failed.")
        => $$"""{"type":"error","sequence_number":10,"code":{{JsonSerializer.Serialize(code)}},"message":{{JsonSerializer.Serialize(message)}}}""";

    internal static string ItemDone(string item)
        => $$"""{"type":"response.output_item.done","sequence_number":3,"output_index":0,"item":{{item}}}""";

    internal static string TextDelta(string text)
        => $$"""{"type":"response.output_text.delta","sequence_number":2,"item_id":"msg1","output_index":0,"content_index":0,"delta":{{JsonSerializer.Serialize(text)}}}""";

    internal static string Prefix(string text = "partial") => Sse(
        ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
        """{"type":"response.reasoning_summary_text.delta","sequence_number":1,"item_id":"rs1","output_index":0,"summary_index":0,"delta":"thinking"}""",
        TextDelta(text));

    internal static string CompleteStream(string text = "ok") => Sse(
        ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), TextDelta(text),
        ResponseEvent("response.completed", Envelope(output: $"[{TextItem(text)}]")));

    internal static string Sse(params string[] events) => string.Concat(events.Select(json =>
        $"event: {JsonElement.Parse(json).GetProperty("type").GetString()}\ndata: {JsonSerializer.Serialize(JsonElement.Parse(json))}\n\n"));

    internal static HttpResponseMessage SseResponse(string sse)
        => StreamResponse(new MemoryStream(Encoding.UTF8.GetBytes(sse)));

    internal static HttpResponseMessage StreamResponse(Stream body)
        => new(HttpStatusCode.OK) { Content = new TrackingSseContent(body) };

    internal static async Task Collect(IAsyncEnumerable<ChatResponseUpdate> stream, List<ChatResponseUpdate> updates)
    {
        await foreach (ChatResponseUpdate update in stream) updates.Add(update);
    }

    internal static void AssertFailure(SimulacrumChatException failure, IModelInfo model, string? code = "server_error", string? message = "Generation failed.")
    {
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(Provider.OpenAI, failure.Provider);
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(code is not null, failure.Data.Contains(ErrorCodeKey));
        Assert.AreEqual(message is not null, failure.Data.Contains(ErrorMessageKey));
        if (code is not null) Assert.AreEqual(code, failure.Data[ErrorCodeKey]);
        if (message is not null) Assert.AreEqual(message, failure.Data[ErrorMessageKey]);
        if (!string.IsNullOrWhiteSpace(code)) StringAssert.Contains(failure.Message, code);
        if (!string.IsNullOrWhiteSpace(message)) StringAssert.Contains(failure.Message, message);
        if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(message)) Assert.AreEqual(FailureMessage, failure.Message);
    }

    internal static void AssertPartialUpdates(List<ChatResponseUpdate> updates, string text = "partial", string reasoning = "thinking")
    {
        Assert.AreEqual(text, string.Concat(updates.Select(update => update.Text)));
        Assert.AreEqual(reasoning, string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text)));
        Assert.IsTrue(updates.All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>());
        Assert.IsEmpty(updates.SelectMany(update => update.Contents).OfType<UsageContent>());
    }
}
