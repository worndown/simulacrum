using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Tests.Providers;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Converters;

[TestClass]
[TestCategory("Unit")]
public sealed class GoogleInteractionsUsageTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UsageWithoutContentOrFinishReason_IsConverted(bool streaming)
    {
        string usage = Envelope(usage: Usage());
        using ScriptedHttpHandler handler = Handler(streaming, streaming
            ? [usage, Envelope(Candidate(reason: "STOP"))] : [usage]);
        using var client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertUsage(response.Usage);
            Assert.AreEqual(3L, response.Usage!.CachedInputTokenCount);
            Assert.AreEqual(4L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(5L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
            AssertEmptyAssistant(response, streaming ? ChatFinishReason.Stop : null);
        }
        if (streaming) AssertTerminal(captured, ChatFinishReason.Stop);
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
            _ => [finish, Envelope(usage: Usage(0, 0, 0)), Envelope()]
        };
        using ScriptedHttpHandler handler = Handler(true, events);
        using var client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, true);
        foreach (ChatResponse response in captured.Responses)
        {
            if (scenario == "zero") AssertUsage(response.Usage, 0, 0, 0);
            else AssertUsage(response.Usage);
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
        using var client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            AssertUsage(response.Usage, 0, 0, 0);
            Assert.AreEqual(0L, response.Usage!.CachedInputTokenCount);
            Assert.AreEqual(0L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(0L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
        }
        if (streaming) AssertTerminal(captured, ChatFinishReason.ContentFilter);
    }

    [TestMethod]
    public async Task Streaming_LatestUsageObjectReplacesEarlierCountsWithoutMerging()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate("{}", "STOP"), usage: Usage()),
            Envelope(usage: "{\"promptTokenCount\":7}"), Envelope());
        using var client = GoogleTestSupport.ChatClient(handler);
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
    public async Task Streaming_EmptyUsageObjectReplacesEarlierCountsAndMissingEventsDoNotEraseIt()
    {
        using ScriptedHttpHandler handler = Handler(true,
            Envelope(Candidate("{}", "STOP"), usage: Usage()),
            Envelope(usage: "{}"), Envelope(usage: "null"), Envelope());
        using var client = GoogleTestSupport.ChatClient(handler);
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
        using var client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            if (!streaming && (usage is "omitted" or "null")) Assert.IsNull(response.Usage);
            else
            {
                Assert.IsNotNull(response.Usage);
                Assert.AreEqual(usage.Contains('7') ? (long?)7 : null, response.Usage.InputTokenCount);
                Assert.AreEqual(usage.Contains('7') ? (long?)0 : null, response.Usage.OutputTokenCount);
                Assert.IsNull(response.Usage.TotalTokenCount);
            }
        }
        if (streaming) AssertTerminal(captured, ChatFinishReason.Stop);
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
        using var client = GoogleTestSupport.ChatClient(handler);
        CapturedResponses captured = await Capture(client, streaming);
        foreach (ChatResponse response in captured.Responses)
        {
            Assert.AreEqual("firstsecond", response.Text);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            AssertUsage(response.Usage, 15, 5, 20);
            Assert.AreEqual(6L, response.Usage!.CachedInputTokenCount);
            Assert.AreEqual(8L, response.Usage.ReasoningTokenCount);
            Assert.AreEqual(10L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
        }
        if (streaming) AssertTerminal(captured, ChatFinishReason.Stop);
        Assert.HasCount(2, handler.Requests);
        using JsonDocument initial = JsonDocument.Parse(handler.Requests[0].Body!);
        using JsonDocument continued = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.IsFalse(initial.RootElement.TryGetProperty("continuationToken", out _));
        Assert.AreEqual(token, continued.RootElement.GetProperty("continuationToken").GetString());
        Assert.IsTrue(JsonElement.DeepEquals(initial.RootElement.GetProperty("contents"), continued.RootElement.GetProperty("contents")));
    }
}
