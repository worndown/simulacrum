using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.GoogleInteractionsTestSupport;

namespace AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleUsageTests
{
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
