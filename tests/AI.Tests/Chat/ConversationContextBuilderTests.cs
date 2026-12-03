using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;

namespace Simulacrum.AI.Tests.Chat;

/// <summary>
/// Verifies the context builder shapes only the outbound request: completed-turn history is
/// transformed on the way to the model, while the persisted transcript (<c>Messages</c>) and the
/// in-flight turn stay full-fidelity.
/// </summary>
[TestClass]
public sealed class ConversationContextBuilderTests
{
    private static readonly Dictionary<string, object?> EchoArgs = new() { ["value"] = "x" };

    [TestMethod]
    public async Task PriorTurnReasoning_StrippedFromRequest_ButKeptInTranscript()
    {
        ChatMessage priorAssistant = new(ChatRole.Assistant, new List<AIContent>
        {
            new TextReasoningContent("prior thinking") { ProtectedData = "sig" },
            new TextContent("prior answer")
        });
        ChatMessage[] history = new[] { new ChatMessage(ChatRole.User, "earlier q"), priorAssistant };

        FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("follow-up"));
        Conversation conversation = new(
            Guid.NewGuid(), "t", ConversationPath.Root, default, default, false, false, history, client)
        {
            ContextBuilder = StripReasoning()
        };

        await conversation.CompleteAsync(Chat.User("new q"));

        // What was sent to the model: prior reasoning gone, prior text kept, new user message present.
        IReadOnlyList<ChatMessage> sent = client.Calls.Single();
        Assert.IsFalse(sent.SelectMany(m => m.Contents).OfType<TextReasoningContent>().Any());
        CollectionAssert.AreEqual(new[] { "earlier q", "prior answer", "new q" }, sent.Select(m => m.Text).ToArray());

        // What is persisted: the prior reasoning (and its signature) is still in the transcript.
        TextReasoningContent keptReasoning = conversation.Messages[1].Contents.OfType<TextReasoningContent>().Single();
        Assert.AreEqual("prior thinking", keptReasoning.Text);
        Assert.AreEqual("sig", keptReasoning.ProtectedData);
    }

    [TestMethod]
    public async Task CurrentTurnReasoning_SentVerbatim_DuringToolLoop()
    {
        // First model call returns reasoning + a tool call; the loop must resend that reasoning
        // verbatim on the second call (current turn is never shaped).
        FakeChatClient client = new FakeChatClient()
            .RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant, new List<AIContent>
            {
                new TextReasoningContent("mid-turn thinking") { ProtectedData = "signature" },
                Chat.CallTool("echo", "c1", EchoArgs)
            })))
            .RespondWith(Chat.AssistantText("done"));
        Conversation conversation = new(client) { ContextBuilder = StripReasoning() };

        await conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Echo()));

        Assert.AreEqual(2, client.CallCount);
        IReadOnlyList<ChatMessage> secondCall = client.Calls[1];
        CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.Tool },
            secondCall.Select(message => message.Role).ToArray());
        Assert.AreEqual("hi", secondCall[0].Text);
        TextReasoningContent reasoning = secondCall[1].Contents.OfType<TextReasoningContent>().Single();
        Assert.AreEqual("mid-turn thinking", reasoning.Text);
        Assert.AreEqual("signature", reasoning.ProtectedData);
        FunctionCallContent call = secondCall[1].Contents.OfType<FunctionCallContent>().Single();
        Assert.AreEqual("echo", call.Name);
        Assert.AreEqual("c1", call.CallId);
        Assert.AreEqual("x", call.Arguments!["value"]);
        FunctionResultContent result = secondCall[2].Contents.OfType<FunctionResultContent>().Single();
        Assert.AreEqual("c1", result.CallId);
        Assert.AreEqual("\"x\"", System.Text.Json.JsonSerializer.Serialize(result.Result));
    }

    [TestMethod]
    public async Task NoContextBuilder_SendsFullHistoryVerbatim()
    {
        ChatMessage priorAssistant = new(ChatRole.Assistant, new List<AIContent>
        {
            new TextReasoningContent("prior thinking") { ProtectedData = "prior signature" },
            new TextContent("prior answer")
        });
        ChatMessage[] history = new[] { new ChatMessage(ChatRole.User, "earlier q"), priorAssistant };

        FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("follow-up"));
        Conversation conversation = new(
            Guid.NewGuid(), "t", ConversationPath.Root, default, default, false, false, history, client);

        await conversation.CompleteAsync(Chat.User("new q"));

        // Default behavior (builder is null): nothing stripped.
        IReadOnlyList<ChatMessage> sent = client.Calls.Single();
        CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.User },
            sent.Select(message => message.Role).ToArray());
        CollectionAssert.AreEqual(new[] { "earlier q", "prior answer", "new q" },
            sent.Select(message => message.Text).ToArray());
        TextReasoningContent reasoning = sent[1].Contents.OfType<TextReasoningContent>().Single();
        Assert.AreEqual("prior thinking", reasoning.Text);
        Assert.AreEqual("prior signature", reasoning.ProtectedData);
    }

    private static ContextBuilder StripReasoning()
        => new([new StripReasoningProcessor()]);
}