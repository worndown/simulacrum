using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleUsageTests
{
    public static IEnumerable<object[]> CompletionCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (bool autoInvoke in new[] { false, true })
        foreach (string scenario in new[] { "canonical", "reasoning_only", "content_free" })
            yield return [streaming, autoInvoke, scenario];
    }

    [TestMethod]
    [DynamicData(nameof(CompletionCases))]
    public async Task Completion_CommitsNormalizedThinkingUsageInLastTurnResponses(
        bool streaming, bool autoInvoke, string scenario)
    {
        const string thinkingUsage = """
            {"promptTokenCount":8,"thoughtsTokenCount":24,"totalTokenCount":40,
             "cachedContentTokenCount":3,"toolUsePromptTokenCount":5}
            """;
        string candidate = scenario switch
        {
            "canonical" => PartsCandidate("STOP", [TextPart("answer"), TextPart("thinking", thought: true)]),
            "reasoning_only" => PartsCandidate("MAX_TOKENS", [TextPart("thinking", thought: true)]),
            _ => Candidate(reason: "MAX_TOKENS")
        };
        using ScriptedHttpHandler handler = Handler(streaming,
            Envelope(candidate, usage: scenario == "canonical" ? Usage(8, 8, 40, thoughts: 24) : thinkingUsage));
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        ChatMessage user = Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        if (streaming)
        {
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(user)) updates.Add(update);
        }
        else
        {
            IReadOnlyList<ChatResponse> returned = await conversation.CompleteAsync(user);
            CollectionAssert.AreEqual(returned.ToArray(), conversation.LastTurnResponses.ToArray());
        }

        Assert.HasCount(1, conversation.LastTurnResponses);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.HasCount(1, response.Messages);
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(user, conversation.Messages[0]);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
        Assert.AreEqual(scenario == "canonical" ? "answer" : "", response.Text);
        Assert.AreEqual(response.Text, conversation.Messages[1].Text);
        CollectionAssert.AreEqual(scenario == "content_free" ? Array.Empty<string>() : new[] { "thinking" },
            conversation.Messages[1].Contents.OfType<TextReasoningContent>().Select(content => content.Text).ToArray());
        AssertUsage(response.Usage, 8, scenario == "canonical" ? 32 : 24, 40);
        Assert.AreEqual(24L, response.Usage!.ReasoningTokenCount);
        Assert.AreEqual(3L, response.Usage.CachedInputTokenCount);
        Assert.HasCount(1, response.Usage.AdditionalCounts!);
        Assert.AreEqual(5L, response.Usage.AdditionalCounts!["ToolUsePromptTokenCount"]);
        ChatFinishReason finish = scenario == "canonical" ? ChatFinishReason.Stop : ChatFinishReason.Length;
        Assert.AreEqual(finish, response.FinishReason);
        if (streaming) AssertTerminal(new([response], updates), finish);
        Assert.HasCount(1, handler.Requests);
    }

    [TestMethod]
    [DataRow("before_finish", false)]
    [DataRow("before_finish", true)]
    [DataRow("trailing", false)]
    [DataRow("trailing", true)]
    public async Task Streaming_CommitsLatestUsageAcrossFinishAndMissingMetadata(string scenario, bool autoInvoke)
    {
        const string expected = "  answer\n";
        string[] events = scenario switch
        {
            "before_finish" =>
            [
                Envelope(TextCandidate(expected), usage: Usage()),
                Envelope(Candidate(reason: "STOP")),
                Envelope(usage: "null"), Envelope()
            ],
            _ =>
            [
                Envelope(TextCandidate(expected, "STOP"), usage: Usage(3, 1, 4)),
                Envelope(usage: Usage()),
                Envelope(usage: "null"), Envelope()
            ]
        };
        using ScriptedHttpHandler handler = Handler(true, events);
        using var client = ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = autoInvoke };
        ChatMessage user = Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(user)) updates.Add(update);

        CollectionAssert.AreEqual(new[] { expected }, updates.SelectMany(update => update.Contents)
            .OfType<TextContent>().Select(content => content.Text).ToArray());
        Assert.HasCount(1, conversation.LastTurnResponses);
        ChatResponse response = conversation.LastTurnResponses.Single();
        Assert.HasCount(1, response.Messages);
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(user, conversation.Messages[0]);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
        Assert.AreEqual(expected, response.Text);
        Assert.AreEqual(expected, conversation.Messages[1].Text);
        AssertUsage(response.Usage);
        Assert.AreEqual(3L, response.Usage!.CachedInputTokenCount);
        Assert.AreEqual(4L, response.Usage.ReasoningTokenCount);
        Assert.IsNotNull(response.Usage.AdditionalCounts);
        Assert.HasCount(1, response.Usage.AdditionalCounts);
        Assert.AreEqual(5L, response.Usage.AdditionalCounts["ToolUsePromptTokenCount"]);
        AssertTerminal(new([response], updates), ChatFinishReason.Stop);
        Assert.HasCount(2, updates);
        Assert.HasCount(1, handler.Requests);
    }
}
