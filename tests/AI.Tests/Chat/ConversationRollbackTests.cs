using Simulacrum.AI.Chat;

namespace AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationRollbackTests
    {
        private static readonly Dictionary<string, object?> EchoArgs = new() { ["value"] = "x" };

        [TestMethod]
        public async Task CompleteAsync_FirstModelCallThrows_RollsBackUserMessage()
        {
            var client = new FakeChatClient().ThrowOnResponse(new InvalidOperationException("boom"));
            var conversation = new Conversation(client);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => conversation.CompleteAsync(Chat.User("hi")));

            Assert.IsEmpty(conversation.Messages);
        }

        [TestMethod]
        public async Task CompleteAsync_ToolLoopCallThrows_RollsBackEntireTurn()
        {
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantCalls(Chat.CallTool("echo", "c1", EchoArgs)))
                .ThrowOnResponse(new InvalidOperationException("boom"));
            var conversation = new Conversation(client);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => conversation.CompleteAsync(Chat.User("hi"), Tools.With(Tools.Echo())));

            Assert.IsEmpty(conversation.Messages);
        }

        [TestMethod]
        public async Task CompleteAsync_FailingTurn_PreservesMessagesFromPriorTurns()
        {
            var client = new FakeChatClient()
                .RespondWith(Chat.AssistantText("first"))
                .ThrowOnResponse(new InvalidOperationException("boom"));
            var conversation = new Conversation(client);

            await conversation.CompleteAsync(Chat.User("hi"));
            Assert.HasCount(2, conversation.Messages);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => conversation.CompleteAsync(Chat.User("again")));

            Assert.HasCount(2, conversation.Messages);
        }

        [TestMethod]
        public async Task CompleteAsync_Cancelled_RollsBackAndSurfacesCancellation()
        {
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("never"));
            var conversation = new Conversation(client);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(() => conversation.CompleteAsync(Chat.User("hi"), null, cts.Token));

            Assert.IsEmpty(conversation.Messages);
        }
    }
}