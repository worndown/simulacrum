using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class OpenAIResponsesHostedSearchTestSupport
{
    internal const string FailedCode = "openai_responses_hosted_search_failed";
    internal const string IncompleteCode = "openai_responses_hosted_search_incomplete";
    internal const string SearchTypeKey = "openai.responses.hosted_search_type";
    internal const string SearchStatusKey = "openai.responses.hosted_search_status";
    internal const string ItemIdKey = "openai.responses.item_id";
    internal const string Answer = "usable answer 🧪";
    internal static string[] SearchTypes => ["web_search", "file_search"];

    internal static IEnumerable<string?> Statuses(string type)
        => type == "web_search"
            ? ["completed", "failed", "in_progress", "searching", null, "omitted"]
            : ["completed", "failed", "incomplete", "in_progress", "searching", null, "omitted"];

    internal static string StatusItem(string type, string? status, string? id = "search1")
        => SearchItem(type, status == "omitted" ? null : status, id, status == "omitted");

    internal static void AssertSearch(ErrorContent error, string type, string? status, string? id = "search1")
    {
        if (status == "omitted")
        {
            status = null;
        }

        Assert.AreEqual(status == "failed" ? FailedCode : IncompleteCode, error.ErrorCode);
        Assert.AreEqual($"Hosted {(type == "web_search" ? "web" : "file")} search call {(status == "failed" ? "failed." : "did not complete.")}", error.Message);
        Assert.IsNull(error.Details);
        ResponseItem raw = (ResponseItem)error.RawRepresentation!;
        Assert.AreEqual(id, raw.Id);
        string? nativeStatus = raw switch
        {
            WebSearchCallResponseItem web => web.Status?.ToString(),
            FileSearchCallResponseItem file => file.Status?.ToString(),
            _ => throw new AssertFailedException("Expected a native hosted search item.")
        };
        Assert.AreEqual(type == "web_search", raw is WebSearchCallResponseItem);
        Assert.AreEqual(status switch
        {
            "in_progress" => "InProgress", "searching" => "Searching", "failed" => "Failed",
            "incomplete" => "Incomplete", null => null,
            _ => throw new AssertFailedException("Expected an unfinished search status.")
        }, nativeStatus);
        Dictionary<string, object?> expected = new() { [SearchTypeKey] = type };
        if (id is not null)
        {
            expected[ItemIdKey] = id;
        }

        if (status is not null)
        {
            expected[SearchStatusKey] = status;
        }

        Assert.IsNotNull(error.AdditionalProperties);
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), error.AdditionalProperties.Keys.ToArray());
        foreach (KeyValuePair<string, object?> pair in expected)
        {
            Assert.AreEqual(pair.Value, error.AdditionalProperties[pair.Key]);
        }
    }

    internal static HttpResponseMessage SearchReply(bool streaming, string envelope, params string[] items)
        => streaming ? SseResponse(FunctionStream(envelope, items)) : ScriptedHttpHandler.JsonResponse(envelope);

    internal static void AssertSearchReplay(string body, string? text, bool hasCall = false)
    {
        using JsonDocument request = JsonDocument.Parse(body);
        JsonElement[] input = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
        Assert.IsFalse(input.Any(item => item.GetProperty("type").GetString() is "web_search_call" or "file_search_call"));
        Assert.IsFalse(body.Contains("openai_responses_hosted_search", StringComparison.Ordinal));
        Assert.IsFalse(body.Contains("search1", StringComparison.Ordinal));
        string[] assistantText = input.Where(item => item.GetProperty("type").GetString() == "message" &&
                                                     item.GetProperty("role").GetString() == "assistant")
            .SelectMany(item => item.GetProperty("content").EnumerateArray())
            .Where(part => part.GetProperty("type").GetString() == "output_text")
            .Select(part => part.GetProperty("text").GetString()!).ToArray();
        if (text is null)
        {
            Assert.IsEmpty(assistantText);
        }
        else
        {
            CollectionAssert.AreEqual(new[] { text }, assistantText);
        }

        JsonElement[] calls = input.Where(item => item.GetProperty("type").GetString() == "function_call").ToArray();
        JsonElement[] results = input.Where(item => item.GetProperty("type").GetString() == "function_call_output").ToArray();
        Assert.HasCount(hasCall ? 1 : 0, calls);
        Assert.HasCount(hasCall ? 1 : 0, results);
        if (hasCall)
        {
            Assert.AreEqual("call1", calls[0].GetProperty("call_id").GetString());
            Assert.AreEqual("{}", calls[0].GetProperty("arguments").GetString());
            Assert.AreEqual("call1", results[0].GetProperty("call_id").GetString());
            Assert.AreEqual("tool result", results[0].GetProperty("output").GetString());
        }
    }
}