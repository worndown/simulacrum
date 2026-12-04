using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI.Responses;
using static Simulacrum.AI.Core.Tests.Utilities.OpenAIResponsesTestSupport;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal static class OpenAIResponsesUsageTestSupport
{
    internal const string DetailsKey = "openai.responses.incomplete_details";
    internal const string ReasonKey = "openai.responses.incomplete_reason";

    private const string PopulatedUsage = """
                                          {"input_tokens":35,"output_tokens":99,"total_tokens":999,
                                           "input_tokens_details":{"cached_tokens":3},"output_tokens_details":{"reasoning_tokens":11}}
                                          """;

    private const string ZeroUsage = """
                                     {"input_tokens":0,"output_tokens":0,"total_tokens":0,
                                      "input_tokens_details":{"cached_tokens":0},"output_tokens_details":{"reasoning_tokens":0}}
                                     """;

    internal static IEnumerable<string?> Reasons => [null, "max_output_tokens", "content_filter"];

    internal static IEnumerable<object?[]> TextCases()
    {
        string[] states = ["present", "null", "omitted"];
        string[] usages =
        [
            "null", "omitted", "zero",
            .. states.SelectMany(input => states.Select(output => $"{input}/{output}"))
        ];
        foreach (bool streaming in new[] { false, true })
        foreach (string? reason in Reasons)
        foreach (string usage in usages)
        {
            yield return [streaming, reason, usage];
        }
    }

    internal static string UsageEnvelope(string? reason, string usageCase, string output = "[]")
    {
        string usage;
        if (usageCase is "null" or "omitted")
        {
            usage = "null";
        }
        else if (usageCase == "zero")
        {
            usage = ZeroUsage;
        }
        else
        {
            JsonObject details = JsonNode.Parse(PopulatedUsage)!.AsObject();
            string[] states = usageCase.Split('/');
            SetDetail(details, "input_tokens_details", states[0]);
            SetDetail(details, "output_tokens_details", states[1]);
            usage = details.ToJsonString();
        }

        string envelope = Envelope(reason is null ? "completed" : "incomplete", output: output,
            incompleteDetails: reason is null ? null : IncompleteDetails(reason), usage: usage);
        if (usageCase != "omitted")
        {
            return envelope;
        }

        JsonObject response = JsonNode.Parse(envelope)!.AsObject();
        Assert.IsTrue(response.Remove("usage"));
        return response.ToJsonString();
    }

    internal static string TerminalEvent(string? reason, string envelope)
        => ResponseEvent(reason is null ? "response.completed" : "response.incomplete", envelope);

    internal static string TextStream(string? reason, string envelope, string text)
        => Sse(ResponseEvent("response.created", Envelope("in_progress", nullUsage: true)),
            TextDelta(text[..3]), TextDelta(text[3..]), ItemDone(TextItem(text)), TerminalEvent(reason, envelope));

    internal static ChatFinishReason FinishReason(string? reason, bool hasCalls = false)
        => reason switch
        {
            "content_filter" => ChatFinishReason.ContentFilter,
            "max_output_tokens" => ChatFinishReason.Length,
            _ => hasCalls ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop
        };

    internal static void AssertUsage(UsageDetails? usage, string usageCase)
    {
        if (usageCase is "null" or "omitted")
        {
            Assert.IsNull(usage);
            return;
        }

        Assert.IsNotNull(usage);
        if (usageCase == "zero")
        {
            Assert.AreEqual(0L, usage.InputTokenCount);
            Assert.AreEqual(0L, usage.OutputTokenCount);
            Assert.AreEqual(0L, usage.TotalTokenCount);
            Assert.AreEqual(0L, usage.CachedInputTokenCount);
            Assert.AreEqual(0L, usage.ReasoningTokenCount);
            return;
        }

        Assert.AreEqual(35L, usage.InputTokenCount);
        Assert.AreEqual(99L, usage.OutputTokenCount);

        // Preserve the adapter's input + output calculation, even if the wire total differs.
        Assert.AreEqual(134L, usage.TotalTokenCount);
        string[] states = usageCase.Split('/');
        Assert.AreEqual(states[0] == "present" ? (long?)3 : null, usage.CachedInputTokenCount);
        Assert.AreEqual(states[1] == "present" ? (long?)11 : null, usage.ReasoningTokenCount);
    }

    internal static void AssertMetadata(ChatResponse response, string? reason, bool hasCalls = false)
    {
        Assert.AreEqual(FinishReason(reason, hasCalls), response.FinishReason);
        Assert.AreEqual("resp1", response.ResponseId);
        Assert.AreEqual("test-model", response.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), response.CreatedAt);
        if (reason is null)
        {
            Assert.IsNull(response.AdditionalProperties);
        }
        else
        {
            Assert.AreEqual(reason, response.AdditionalProperties![ReasonKey]);
            ResponseIncompleteStatusDetails details = (ResponseIncompleteStatusDetails)response.AdditionalProperties[DetailsKey]!;
            Assert.AreEqual(reason, details.Reason!.Value.ToString());
        }
    }

    internal static void AssertTerminal(List<ChatResponseUpdate> updates, string? reason, string usageCase, bool hasCalls = false)
    {
        ChatResponseUpdate terminal = updates.Last();
        Assert.AreEqual(ChatRole.Assistant, terminal.Role);
        Assert.AreEqual(FinishReason(reason, hasCalls), terminal.FinishReason);
        Assert.AreEqual("resp1", terminal.ResponseId);
        Assert.AreEqual("test-model", terminal.ModelId);
        Assert.AreEqual(DateTimeOffset.FromUnixTimeSeconds(1700000000), terminal.CreatedAt);
        Assert.IsTrue(updates.SkipLast(1).All(update => update.FinishReason is null));
        Assert.IsEmpty(updates.SkipLast(1).SelectMany(update => update.Contents).OfType<UsageContent>());
        UsageContent[] contents = updates.SelectMany(update => update.Contents).OfType<UsageContent>().ToArray();
        if (usageCase is "null" or "omitted")
        {
            Assert.IsEmpty(contents);
        }
        else
        {
            Assert.HasCount(1, contents);
            Assert.AreSame(contents[0], terminal.Contents.OfType<UsageContent>().Single());
            AssertUsage(contents[0].Details, usageCase);
        }
    }

    private static void SetDetail(JsonObject usage, string property, string state)
    {
        if (state == "null")
        {
            usage[property] = null;
        }
        else if (state == "omitted")
        {
            Assert.IsTrue(usage.Remove(property));
        }
    }
}