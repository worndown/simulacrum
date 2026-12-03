using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI;
using Simulacrum.AI.Clients.OpenAI.Responses;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class OpenAIResponsesTestSupport
{
    internal const string ErrorCodeKey = "openai.responses.error_code";
    internal const string ErrorMessageKey = "openai.responses.error_message";
    internal const string FailureMessage = "OpenAI Responses provider reported a failure.";
    internal const string PrematureEofMessage = "OpenAI Responses stream ended before receiving response.completed or response.incomplete.";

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
        if (code is not null)
        {
            details["code"] = code;
        }

        if (message is not null)
        {
            details["message"] = message;
        }

        return JsonSerializer.Serialize(details);
    }

    internal static string Envelope(string? status = "completed", string? error = null, string output = "[]", bool nullUsage = false,
        string? incompleteDetails = null, string? usage = null)
        => $$"""
             {"id":"resp1","object":"response","created_at":1700000000,"status":{{JsonSerializer.Serialize(status)}},
              "model":"test-model","error":{{error ?? "null"}},"output":{{output}},"usage":{{(nullUsage ? "null" : usage ?? Usage)}},
              "incomplete_details":{{incompleteDetails ?? "null"}}}
             """;

    internal static string FunctionItem(string? status = "completed", string arguments = "{}", string? id = "fc1",
        string callId = "call1", string name = "echo")
    {
        Dictionary<string, string> item = new()
        {
            ["type"] = "function_call", ["call_id"] = callId, ["name"] = name, ["arguments"] = arguments
        };
        if (id is not null)
        {
            item["id"] = id;
        }

        if (status is not null)
        {
            item["status"] = status;
        }

        return JsonSerializer.Serialize(item);
    }

    internal static string IncompleteDetails(string? reason = "max_output_tokens")
        => reason is null ? "{}" : JsonSerializer.Serialize(new { reason });

    internal static string FunctionStream(string envelope, params string[] items)
        => Sse([
            ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            .. items.Select((item, index) => ItemDone(item, index)),
            ResponseEvent(JsonElement.Parse(envelope).GetProperty("status").GetString() == "incomplete"
                ? "response.incomplete"
                : "response.completed", envelope)
        ]);

    internal static string TextItem(string text) => $$"""
                                                      {"type":"message","id":"msg1","role":"assistant","status":"completed",
                                                       "content":[{"type":"output_text","text":{{JsonSerializer.Serialize(text)}},"annotations":[]}]}
                                                      """;

    internal static string ResponseEvent(string type, string? response)
        => $$"""{"type":{{JsonSerializer.Serialize(type)}},"sequence_number":10,"response":{{response ?? "null"}}}""";

    internal static string ErrorEvent(string? code = "server_error", string? message = "Generation failed.")
        => $$"""{"type":"error","sequence_number":10,"code":{{JsonSerializer.Serialize(code)}},"message":{{JsonSerializer.Serialize(message)}}}""";

    internal static string ItemDone(string item, int outputIndex = 0)
        => $$"""{"type":"response.output_item.done","sequence_number":3,"output_index":{{outputIndex}},"item":{{item}}}""";

    internal static string SearchItem(string type, string? status = "failed", string? id = "search1", bool omitStatus = false)
    {
        Dictionary<string, object?> item = new() { ["type"] = type + "_call" };
        if (id is not null)
        {
            item["id"] = id;
        }

        if (!omitStatus)
        {
            item["status"] = status;
        }

        if (type == "web_search")
        {
            item["action"] = new { type = "search", query = "test query" };
        }
        else
        {
            item["queries"] = new[] { "test query" };
        }

        return JsonSerializer.Serialize(item);
    }

    internal static string SearchNotification(string type, string status, int outputIndex = 0)
        => $$"""{"type":{{JsonSerializer.Serialize("response." + type + "_call." + status)}},"sequence_number":2,"item_id":"search1","output_index":{{outputIndex}}}""";

    internal static string TextDelta(string text, int outputIndex = 0, int contentIndex = 0, string itemId = "msg1")
        => $$"""{"type":"response.output_text.delta","sequence_number":2,"item_id":{{JsonSerializer.Serialize(itemId)}},"output_index":{{outputIndex}},"content_index":{{contentIndex}},"delta":{{JsonSerializer.Serialize(text)}}}""";

    internal static string RefusalPart(string refusal)
        => $$"""{"type":"refusal","refusal":{{JsonSerializer.Serialize(refusal)}}}""";

    internal static string MessageItem(string content, string id = "msg1")
        => $$"""{"type":"message","id":{{JsonSerializer.Serialize(id)}},"role":"assistant","status":"completed","content":[{{content}}]}""";

    internal static string RefusalItem(string refusal) => MessageItem(RefusalPart(refusal));

    internal static string RefusalPrelude(string refusal)
        => Sse(
            $$"""{"type":"response.refusal.delta","sequence_number":1,"item_id":"msg1","output_index":0,"content_index":0,"delta":{{JsonSerializer.Serialize(refusal)}}}""",
            """{"type":"response.refusal.delta","sequence_number":2,"item_id":"msg1","output_index":0,"content_index":0,"delta":""}""",
            $$"""{"type":"response.refusal.done","sequence_number":3,"item_id":"msg1","output_index":0,"content_index":0,"refusal":{{JsonSerializer.Serialize(refusal)}}}""",
            $$"""{"type":"response.content_part.done","sequence_number":4,"item_id":"msg1","output_index":0,"content_index":0,"part":{{RefusalPart(refusal)}}}""");

    internal static string RefusalStream(string refusal, bool includePrelude = true)
        => Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)))
           + (includePrelude ? RefusalPrelude(refusal) : "")
           + Sse(ItemDone(RefusalItem(refusal)),
               ResponseEvent("response.completed", Envelope(output: $"[{RefusalItem(refusal)}]")));

    internal static void AssertRefusalReplay(string body, string followUp, params string[] expected)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        JsonElement[] parts = input.Where(item => item.GetProperty("role").GetString() == "assistant")
            .SelectMany(item => item.GetProperty("content").EnumerateArray())
            .Where(part => part.GetProperty("type").GetString() == "refusal").ToArray();
        CollectionAssert.AreEqual(expected, parts.Select(part => part.GetProperty("refusal").GetString()).ToArray());
        foreach (JsonElement part in parts)
        {
            CollectionAssert.AreEquivalent(new[] { "type", "refusal" }, part.EnumerateObject().Select(property => property.Name).ToArray());
        }

        Assert.AreEqual("user", input[^1].GetProperty("role").GetString());
        JsonElement followUpPart = input[^1].GetProperty("content").EnumerateArray().Single();
        Assert.AreEqual("input_text", followUpPart.GetProperty("type").GetString());
        Assert.AreEqual(followUp, followUpPart.GetProperty("text").GetString());
    }

    internal static string Prefix(string text = "partial") => Sse(
        ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
        """{"type":"response.reasoning_summary_text.delta","sequence_number":1,"item_id":"rs1","output_index":0,"summary_index":0,"delta":"thinking"}""",
        TextDelta(text));

    // Each stage stops without a completed or incomplete response envelope.
    internal static string PrematureStream(int stage) => stage switch
    {
        0 => "",
        1 => Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true))),
        2 => Prefix().Replace(Sse(TextDelta("partial")), "", StringComparison.Ordinal),
        3 => Prefix(),
        4 => Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), ItemDone(TextItem("partial"))),
        5 => Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)), ItemDone(RefusalItem("declined"))),
        6 => Prefix() + Sse(ItemDone(FunctionItem(arguments: "{"))),
        7 => Prefix() + Sse(ItemDone(SearchItem("web_search"), 1)),
        8 => Prefix() + Sse(ItemDone(SearchItem("file_search"), 1)),
        9 => Prefix() + Sse(ItemDone(FunctionItem(arguments: "{"), 1),
            ItemDone(SearchItem("web_search"), 2), ItemDone(SearchItem("file_search"), 3)),
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    internal static void AssertPrematureUpdates(List<ChatResponseUpdate> updates, int stage)
    {
        AssertPartialUpdates(updates, stage is 3 or 4 or >= 6 ? "partial" : "", stage is 2 or 3 or >= 6 ? "thinking" : "");
        Assert.HasCount(stage switch { 0 or 1 => 0, 2 or 4 or 5 => 1, _ => 2 }, updates);
        ErrorContent[] errors = updates.SelectMany(update => update.Contents).OfType<ErrorContent>().ToArray();
        Assert.HasCount(stage == 5 ? 1 : 0, errors);
        if (stage == 5)
        {
            Assert.AreEqual("declined", errors[0].Message);
            Assert.IsNotNull(errors[0].RawRepresentation);
        }

        if (stage == 4)
        {
            TextContent text = updates.Single().Contents.OfType<TextContent>().Single();
            Assert.IsNotNull(text.RawRepresentation);
            Assert.AreEqual("partial", text.AdditionalProperties!["openai.responses.completed_text"]);
        }

        Assert.IsTrue(updates.All(update => update.AdditionalProperties is null));
    }

    internal static void AssertPrematureEof(SimulacrumChatException failure, IModelInfo model, Provider? provider = Provider.OpenAI)
    {
        Assert.AreEqual(PrematureEofMessage, failure.Message);
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(provider, failure.Provider);
        Assert.IsNull(failure.InnerException);
        Assert.IsFalse(failure.Data.Contains(ErrorCodeKey));
        Assert.IsFalse(failure.Data.Contains(ErrorMessageKey));
    }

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
        await foreach (ChatResponseUpdate update in stream)
        {
            updates.Add(update);
        }
    }

    internal static void AssertFailure(SimulacrumChatException failure, IModelInfo model, string? code = "server_error", string? message = "Generation failed.")
    {
        Assert.AreSame(model, failure.Model);
        Assert.AreEqual(Provider.OpenAI, failure.Provider);
        Assert.IsNull(failure.InnerException);
        Assert.AreEqual(code is not null, failure.Data.Contains(ErrorCodeKey));
        Assert.AreEqual(message is not null, failure.Data.Contains(ErrorMessageKey));
        if (code is not null)
        {
            Assert.AreEqual(code, failure.Data[ErrorCodeKey]);
        }

        if (message is not null)
        {
            Assert.AreEqual(message, failure.Data[ErrorMessageKey]);
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            StringAssert.Contains(failure.Message, code);
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            StringAssert.Contains(failure.Message, message);
        }

        if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(message))
        {
            Assert.AreEqual(FailureMessage, failure.Message);
        }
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