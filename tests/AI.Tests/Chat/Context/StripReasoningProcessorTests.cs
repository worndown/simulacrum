using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Context;

namespace Simulacrum.AI.Tests.Chat.Context;

[TestClass]
public sealed class StripReasoningProcessorTests
{
    private static readonly ContextProcessingContext Ctx = new();
    private readonly StripReasoningProcessor processor = new();

    [TestMethod]
    public async Task Strips_Reasoning_KeepsOtherContent()
    {
        ChatMessage message = new(ChatRole.Assistant, new List<AIContent>
            {
                new TextReasoningContent("internal thinking") { ProtectedData = "sig" },
                new TextContent("the answer")
            })
            { MessageId = "m1", AuthorName = "bot" };

        IReadOnlyList<ChatMessage> result = await this.processor.ProcessAsync([message], Ctx);

        ChatMessage kept = result.Single();
        Assert.IsFalse(kept.Contents.OfType<TextReasoningContent>().Any());
        Assert.AreEqual("the answer", kept.Text);

        // Metadata preserved on the clone.
        Assert.AreEqual("m1", kept.MessageId);
        Assert.AreEqual("bot", kept.AuthorName);
    }

    [TestMethod]
    public async Task Drops_MessageThatIsPurelyReasoning()
    {
        ChatMessage[] messages = new[]
        {
            new ChatMessage(ChatRole.User, "q"),
            new ChatMessage(ChatRole.Assistant, new List<AIContent> { new TextReasoningContent("just thinking") }),
            new ChatMessage(ChatRole.Assistant, "answer")
        };

        IReadOnlyList<ChatMessage> result = await this.processor.ProcessAsync(messages, Ctx);

        Assert.HasCount(2, result);
        Assert.AreEqual("q", result[0].Text);
        Assert.AreEqual("answer", result[1].Text);
    }

    [TestMethod]
    public async Task DoesNotMutate_OriginalMessages()
    {
        ChatMessage message = new(ChatRole.Assistant, new List<AIContent>
        {
            new TextReasoningContent("thinking"),
            new TextContent("answer")
        });

        _ = await this.processor.ProcessAsync([message], Ctx);

        // The source message is untouched (it still backs the full-fidelity persisted transcript).
        Assert.HasCount(2, message.Contents);
        Assert.IsTrue(message.Contents.OfType<TextReasoningContent>().Any());
    }

    [TestMethod]
    public async Task NoReasoning_ReturnsSameInstance()
    {
        IReadOnlyList<ChatMessage> messages =
        [
            new(ChatRole.User, "q"),
            new(ChatRole.Assistant, "a")
        ];

        IReadOnlyList<ChatMessage> result = await this.processor.ProcessAsync(messages, Ctx);

        Assert.AreSame(messages, result); // no allocation when nothing to strip
    }
}