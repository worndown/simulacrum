using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Core.Tests.Providers.Google;
using Simulacrum.AI.Core.Tests.Utilities;
using static Simulacrum.AI.Core.Tests.Utilities.GoogleInteractionsTestSupport;

namespace Simulacrum.AI.Tests.Chat;

[TestClass]
public sealed class ConversationGoogleBlockedResponseTests
{
    public static IEnumerable<object?[]> BlockedCases()
    {
        foreach (bool streaming in new[] { false, true })
        foreach (string candidates in MissingCandidates)
        foreach (string? reason in BlockReasons)
            yield return [streaming, candidates, reason];
    }

    [TestMethod]
    [DynamicData(nameof(BlockedCases))]
    public async Task BlockedPrompt_CommitsEmptyFilteredAssistantWithDiagnosticsAndUsage(bool streaming, string candidates, string? reason)
    {
        using ScriptedHttpHandler handler = Handler(streaming, Envelope(candidates, Feedback(reason), Usage()));
        using var client = GoogleTestSupport.ChatClient(handler);
        Conversation conversation = new(client) { AutoInvokeTools = true };
        ChatMessage user = global::Simulacrum.AI.Tests.Chat.Chat.User("question");
        List<ChatResponseUpdate> updates = [];
        await Complete(conversation, user, streaming, updates);

        ChatResponse response = AssertCommitted(conversation, user);
        AssertFeedback(response, reason);
        AssertUsage(response.Usage);
        Assert.HasCount(1, handler.Requests);
        if (streaming)
        {
            AssertTerminal(new([response], updates), ChatFinishReason.ContentFilter);
            Assert.AreSame(updates[^1].AdditionalProperties![PromptFeedbackKey], response.AdditionalProperties![PromptFeedbackKey]);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ContentFreeFilteredCandidate_CommitsFinishDiagnosticsAndUsage(bool streaming)
    {
        foreach (string content in EmptyContents)
        {
            using ScriptedHttpHandler handler = Handler(streaming,
                Envelope(Candidate(content, "SAFETY", FinishMessage, Ratings), usage: Usage()));
            using var client = ChatClient(handler, vertexAI: true);
            Conversation conversation = new(client) { AutoInvokeTools = false };
            ChatMessage user = global::Simulacrum.AI.Tests.Chat.Chat.User("question");
            List<ChatResponseUpdate> updates = [];
            await Complete(conversation, user, streaming, updates);

            ChatResponse response = AssertCommitted(conversation, user);
            Assert.AreEqual("SAFETY", response.AdditionalProperties![FinishReasonKey]);
            Assert.AreEqual(FinishMessage, response.AdditionalProperties[FinishMessageKey]);
            AssertRatings(response.AdditionalProperties[SafetyRatingsKey]);
            AssertUsage(response.Usage);
            Assert.HasCount(1, handler.Requests);
            if (streaming) AssertTerminal(new([response], updates), ChatFinishReason.ContentFilter);
        }
    }

    private static async Task Complete(Conversation conversation, ChatMessage user, bool streaming, List<ChatResponseUpdate> updates)
    {
        if (streaming)
            await foreach (ChatResponseUpdate update in conversation.CompleteStreamingAsync(user)) updates.Add(update);
        else
        {
            IReadOnlyList<ChatResponse> responses = await conversation.CompleteAsync(user);
            Assert.AreSame(responses, conversation.LastTurnResponses);
        }
    }

    private static ChatResponse AssertCommitted(Conversation conversation, ChatMessage user)
    {
        Assert.HasCount(1, conversation.LastTurnResponses);
        ChatResponse response = conversation.LastTurnResponses.Single();
        AssertEmptyAssistant(response, ChatFinishReason.ContentFilter);
        Assert.HasCount(2, conversation.Messages);
        Assert.AreSame(user, conversation.Messages[0]);
        Assert.AreSame(response.Messages.Single(), conversation.Messages[1]);
        return response;
    }
}
