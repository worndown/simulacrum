using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Core.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleInteractionsUsageTests
{
    public static IEnumerable<object[]> CountCases()
    {
        foreach (bool streaming in new[] { false, true })
        {
            yield return [streaming, "8", "24", "8", 32L];
            foreach (string prompt in new[] { "8", "omitted" })
            {
                foreach (string candidates in new[] { "omitted", "null", "0" })
                {
                    yield return [streaming, candidates, "24", prompt, 24L];
                }

                foreach (string thoughts in new[] { "omitted", "null" })
                {
                    yield return [streaming, "8", thoughts, prompt, 8L];
                    yield return [streaming, "0", thoughts, prompt, 0L];
                }
            }

            yield return [streaming, "0", "0", "omitted", 0L];
            foreach (string candidates in new[] { "omitted", "null" })
            foreach (string thoughts in new[] { "omitted", "null" })
            foreach (string prompt in new[] { "8", "0", "omitted", "null" })
            {
                yield return [streaming, candidates, thoughts, prompt, prompt is "8" or "0" ? 0L : null!];
            }

            yield return [streaming, "2147483647", "2147483647", "omitted", 4_294_967_294L];
        }
    }

    public static IEnumerable<object[]> ContentCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool thinkingOnly in new[] { false, true })
        foreach (string content in new[] { "answer", "reasoning", "empty" })
        {
            yield return [streaming, thinkingOnly, content];
        }
    }

    [TestMethod]
    [DynamicData(nameof(CountCases))]
    public async Task Usage_NormalizesKnownCandidateAndThoughtCountsThroughSdk(
        bool streaming, string candidates, string thoughts, string prompt, long? expectedOutput)
    {
        // The provider total deliberately differs from input + output in partial/synthetic cases.
        JsonObject metadata = new()
        {
            ["totalTokenCount"] = 40,
            ["cachedContentTokenCount"] = 3,
            ["toolUsePromptTokenCount"] = 5
        };
        foreach ((string key, string value) in new[]
                 {
                     ("candidatesTokenCount", candidates), ("thoughtsTokenCount", thoughts), ("promptTokenCount", prompt)
                 })
        {
            if (value != "omitted")
            {
                metadata[key] = JsonNode.Parse(value);
            }
        }

        using ScriptedHttpHandler handler = Handler(streaming,
            Envelope(Candidate(reason: "MAX_TOKENS"), usage: metadata.ToJsonString()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.IsNotNull(response.Usage);
            Assert.AreEqual(ParseCount(prompt), response.Usage.InputTokenCount);
            Assert.AreEqual(expectedOutput, response.Usage.OutputTokenCount);
            Assert.AreEqual(ParseCount(thoughts), response.Usage.ReasoningTokenCount);
            Assert.AreEqual(40L, response.Usage.TotalTokenCount);
            Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
            Assert.HasCount(1, response.Usage.AdditionalCounts!);
            Assert.AreEqual(5L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
            AssertEmptyAssistant(response, ChatFinishReason.Length);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Length);
        }

        Assert.HasCount(1, handler.Requests);

        static long? ParseCount(string value) => value is "omitted" or "null" ? null : long.Parse(value);
    }

    [TestMethod]
    [DynamicData(nameof(ContentCases))]
    public async Task MaxTokens_RetainsNormalizedUsageWithOrdinaryReasoningOrNoContent(
        bool streaming, bool thinkingOnly, string content)
    {
        JsonObject metadata = (JsonObject)JsonNode.Parse(Usage(8, 8, 40, thoughts: 24))!;
        if (thinkingOnly)
        {
            metadata.Remove("candidatesTokenCount");
        }

        string candidate = content switch
        {
            "answer" => PartsCandidate("MAX_TOKENS", [TextPart("answer"), TextPart("thinking", thought: true)]),
            "reasoning" => PartsCandidate("MAX_TOKENS", [TextPart("thinking", thought: true)]),
            _ => Candidate(reason: "MAX_TOKENS")
        };
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(candidate, usage: metadata.ToJsonString()));
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertUsage(response.Usage, 8, thinkingOnly ? 24 : 32, 40);
            Assert.AreEqual(24L, response.Usage!.ReasoningTokenCount);
            Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
            Assert.AreEqual(5L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual(content == "answer" ? "answer" : "", response.Text);
            CollectionAssert.AreEqual(content == "empty" ? Array.Empty<string>() : new[] { "thinking" },
                response.Messages.Single().Contents.OfType<TextReasoningContent>().Select(item => item.Text).ToArray());
            if (content == "empty")
            {
                AssertEmptyAssistant(response, ChatFinishReason.Length);
            }
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Length);
        }

        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UsageWithoutContentOrFinishReason_IsConverted(bool streaming)
    {
        string usage = Envelope(usage: Usage());
        using ScriptedHttpHandler handler = Handler(streaming, streaming
            ? [usage, Envelope(Candidate(reason: "STOP"))]
            : [usage]);
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertUsage(response.Usage);
            Assert.AreEqual(3L, response.Usage!.CachedInputTokenCount);
            Assert.AreEqual(4L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(5L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
            AssertEmptyAssistant(response, streaming ? ChatFinishReason.Stop : null);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }
    }

    [TestMethod]
    [DataRow("before_finish")]
    [DataRow("trailing")]
    [DataRow("latest")]
    [DataRow("zero")]
    public async Task Streaming_LatestSuppliedUsageWinsAndMissingEventsDoNotEraseIt(string scenario)
    {
        string finish = Envelope(Candidate("{}", "STOP"), usage: scenario is "trailing" or "latest" or "zero" ? Usage(3, 1, 4) : null);
        string[] events = scenario switch
        {
            "before_finish" => [Envelope(TextCandidate("answer"), usage: Usage()), finish, Envelope(usage: "null"), Envelope()],
            "trailing" => [finish, Envelope(usage: Usage()), Envelope()],
            "latest" => [Envelope(usage: Usage(1, 1, 2)), finish, Envelope(usage: Usage()), Envelope(usage: "null")],
            _ => [finish, Envelope(usage: Usage(0, 0, 0, thoughts: 0)), Envelope()]
        };
        using ScriptedHttpHandler handler = Handler(true, events);
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            if (scenario == "zero")
            {
                AssertUsage(response.Usage, 0, 0, 0);
            }
            else
            {
                AssertUsage(response.Usage);
            }
        }

        AssertTerminal(captured, ChatFinishReason.Stop);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ZeroCounts_AreRetainedOnBlockedResponses(bool streaming)
    {
        const string zeroUsage = """
                                 {"promptTokenCount":0,"candidatesTokenCount":0,"totalTokenCount":0,
                                  "cachedContentTokenCount":0,"thoughtsTokenCount":0,"toolUsePromptTokenCount":0}
                                 """;
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(feedback: "{}", usage: zeroUsage));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertUsage(response.Usage, 0, 0, 0);
            Assert.AreEqual(0L, response.Usage!.CachedInputTokenCount);
            Assert.AreEqual(0L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(0L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.ContentFilter);
        }
    }

    [TestMethod]
    public async Task Streaming_LatestUsageObjectReplacesEarlierCountsWithoutMerging()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate("{}", "STOP"), usage: Usage()),
            Envelope(usage: "{\"promptTokenCount\":7}"), Envelope());
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.IsNotNull(response.Usage);
            Assert.AreEqual(7L, response.Usage.InputTokenCount);
            Assert.AreEqual(0L, response.Usage.OutputTokenCount);
            Assert.IsNull(response.Usage.TotalTokenCount);
            Assert.IsNull(response.Usage.CachedInputTokenCount);
            Assert.IsNull(response.Usage.ReasoningTokenCount);
            Assert.IsNull(response.Usage.AdditionalCounts);
        }

        AssertTerminal(captured, ChatFinishReason.Stop);
    }

    [TestMethod]
    public async Task Streaming_ThoughtsOnlyUsageReplacesEarlierCandidateCountsWithoutMerging()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate(reason: "MAX_TOKENS"), usage: Usage(8, 8, 40, thoughts: 24)),
            Envelope(usage: """{"thoughtsTokenCount":24}"""), Envelope(usage: "null"), Envelope());
        using GoogleInteractionsChatClient client = ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.IsNotNull(response.Usage);
            Assert.IsNull(response.Usage.InputTokenCount);
            Assert.AreEqual(24L, response.Usage.OutputTokenCount);
            Assert.AreEqual(24L, response.Usage.ReasoningTokenCount);
            Assert.IsNull(response.Usage.TotalTokenCount);
            Assert.IsNull(response.Usage.CachedInputTokenCount);
            Assert.IsNull(response.Usage.AdditionalCounts);
            AssertEmptyAssistant(response, ChatFinishReason.Length);
        }

        AssertTerminal(captured, ChatFinishReason.Length);
        Assert.HasCount(1, captured.Updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    public async Task Streaming_EmptyUsageObjectReplacesEarlierCountsAndMissingEventsDoNotEraseIt()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate("{}", "STOP"), usage: Usage()),
            Envelope(usage: "{}"), Envelope(usage: "null"), Envelope());
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.IsNotNull(response.Usage);
            Assert.IsNull(response.Usage.InputTokenCount);
            Assert.IsNull(response.Usage.OutputTokenCount);
            Assert.IsNull(response.Usage.TotalTokenCount);
            Assert.IsNull(response.Usage.CachedInputTokenCount);
            Assert.IsNull(response.Usage.ReasoningTokenCount);
            Assert.IsNull(response.Usage.AdditionalCounts);
            AssertEmptyAssistant(response, ChatFinishReason.Stop);
        }

        AssertTerminal(captured, ChatFinishReason.Stop);
        Assert.HasCount(1, captured.Updates);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow(false, "omitted")]
    [DataRow(true, "omitted")]
    [DataRow(false, "null")]
    [DataRow(true, "null")]
    [DataRow(false, "{}")]
    [DataRow(true, "{}")]
    [DataRow(false, "{\"promptTokenCount\":7}")]
    [DataRow(true, "{\"promptTokenCount\":7}")]
    public async Task MissingAndPartialUsage_PreserveExistingCountConversion(bool streaming, string usage)
    {
        using ScriptedHttpHandler handler = Handler(streaming,
            Envelope(Candidate("{}", "STOP"), usage: usage == "omitted" ? null : usage));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            if (!streaming && (usage is "omitted" or "null"))
            {
                Assert.IsNull(response.Usage);
            }
            else
            {
                Assert.IsNotNull(response.Usage);
                Assert.AreEqual(usage.Contains('7') ? (long?)7 : null, response.Usage.InputTokenCount);
                Assert.AreEqual(usage.Contains('7') ? (long?)0 : null, response.Usage.OutputTokenCount);
                Assert.IsNull(response.Usage.TotalTokenCount);
            }
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Continuation_ForwardsTokenAndRetainsSdkCumulativeUsageWithoutDoubleCounting(bool streaming)
    {
        const string token = "Y2hlY2twb2ludA==";
        string first = Envelope(TextCandidate("first", "CONTINUATION", token), usage: Usage());
        string second = Envelope(TextCandidate("second", "STOP"), usage: Usage(5, 3, 8));
        int requests = 0;
        using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(++requests switch
        {
            1 => streaming ? EventStream(Envelope(usage: Usage(1, 1, 2)), first) : ScriptedHttpHandler.JsonResponse(first),
            2 => streaming ? EventStream(Envelope(usage: Usage(1, 1, 2)), second, Envelope()) : ScriptedHttpHandler.JsonResponse(second),
            _ => throw new AssertFailedException("Only two continuation requests are expected.")
        }));
        using GoogleInteractionsChatClient client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("firstsecond", response.Text);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertUsage(response.Usage, 15, 13, 20);
            Assert.AreEqual(6L, response.Usage!.CachedInputTokenCount);
            Assert.AreEqual(8L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(10L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
        }

        if (streaming)
        {
            AssertTerminal(captured, ChatFinishReason.Stop);
        }

        Assert.HasCount(2, handler.Requests);
        using JsonDocument initial = JsonDocument.Parse(handler.Requests[0].Body!);
        using JsonDocument continued = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.IsFalse(initial.RootElement.TryGetProperty("continuationToken", out _));
        Assert.AreEqual(token, continued.RootElement.GetProperty("continuationToken").GetString());
        Assert.IsTrue(JsonElement.DeepEquals(initial.RootElement.GetProperty("contents"), continued.RootElement.GetProperty("contents")));
    }
}