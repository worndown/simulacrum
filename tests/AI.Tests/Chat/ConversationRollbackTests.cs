using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Tests.Utilities;
using static Simulacrum.AI.Tests.Utilities.OpenAIResponsesTestSupport;

namespace AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationRollbackTests
    {
        private static readonly Dictionary<string, object?> EchoArgs = new() { ["value"] = "x" };

        [TestMethod]
        [DataRow("failed")]
        [DataRow("completed")]
        public async Task OpenAIResponsesFailure_RollsBackLaterTurnPreventsToolExecutionAndAllowsRecovery(string status)
        {
            Queue<string> replies = new([
                Envelope(output: $"[{TextItem("baseline answer")}]"),
                Envelope(status, Error(), $"[{TextItem("failed answer")},{FunctionCall}]"),
                Envelope(output: $"[{TextItem("recovered answer")}]")]);
            using ScriptedHttpHandler handler = new((_, _) => Task.FromResult(ScriptedHttpHandler.JsonResponse(replies.Dequeue())));
            using HttpClient http = new(handler);
            using var client = Client(http);
            FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Conversation conversation = new(client, time) { AutoInvokeTools = true };
            int invoked = 0;
            AIFunction tool = AIFunctionFactory.Create(() => { invoked++; return "tool result"; }, "echo");
            time.Advance(TimeSpan.FromMinutes(1));
            await conversation.CompleteAsync(Chat.User("baseline question"));
            ChatMessage[] priorMessages = conversation.Messages.ToArray();
            IReadOnlyList<ChatResponse> priorResponses = conversation.LastTurnResponses;
            DateTimeOffset priorUpdatedAt = conversation.UpdatedAt;
            Assert.HasCount(2, priorMessages);
            Assert.AreEqual("baseline answer", priorResponses.Single().Text);
            time.Advance(TimeSpan.FromMinutes(1));

            SimulacrumChatException failure = await Assert.ThrowsExactlyAsync<SimulacrumChatException>(
                () => conversation.CompleteAsync(Chat.User("failed question"), Tools.With(tool)));

            AssertFailure(failure, client.ModelInfo);
            Assert.AreEqual(0, invoked);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.ToArray());
            Assert.AreSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(priorUpdatedAt, conversation.UpdatedAt);
            Assert.HasCount(2, handler.Requests);
            time.Advance(TimeSpan.FromMinutes(1));

            await conversation.CompleteAsync(Chat.User("recovery question"));

            Assert.HasCount(4, conversation.Messages);
            CollectionAssert.AreEqual(priorMessages, conversation.Messages.Take(2).ToArray());
            Assert.AreEqual("recovered answer", conversation.Messages[^1].Text);
            Assert.AreEqual("recovered answer", conversation.LastTurnResponses.Single().Text);
            Assert.AreNotSame(priorResponses, conversation.LastTurnResponses);
            Assert.AreEqual(time.GetUtcNow(), conversation.UpdatedAt);
            Assert.HasCount(3, handler.Requests);
            string request = handler.Requests[2].Body!;
            StringAssert.Contains(request, "baseline question");
            StringAssert.Contains(request, "baseline answer");
            StringAssert.Contains(request, "recovery question");
            Assert.IsFalse(request.Contains("failed question", StringComparison.Ordinal));
            Assert.IsFalse(request.Contains("failed answer", StringComparison.Ordinal));
            Assert.IsFalse(request.Contains("function_call", StringComparison.Ordinal));
            Assert.IsEmpty(replies);
        }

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
            CollectionAssert.AreEqual(new[] { (Microsoft.Extensions.AI.ChatRole.User, "hi"),
                (Microsoft.Extensions.AI.ChatRole.Assistant, "first") },
                conversation.Messages.Select(message => (message.Role, message.Text)).ToArray());

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => conversation.CompleteAsync(Chat.User("again")));

            CollectionAssert.AreEqual(new[] { (Microsoft.Extensions.AI.ChatRole.User, "hi"),
                (Microsoft.Extensions.AI.ChatRole.Assistant, "first") },
                conversation.Messages.Select(message => (message.Role, message.Text)).ToArray());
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
