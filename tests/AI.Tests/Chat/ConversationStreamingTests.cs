using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;

namespace AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationStreamingTests
    {
        [TestMethod]
        public async Task CompleteStreamingAsync_YieldsUpdatesAndAppendsReassembledMessage()
        {
            var updates = new[]
            {
                new ChatResponseUpdate(ChatRole.Assistant, "Hel") { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, "lo") { MessageId = "m1" },
            };
            var client = new FakeChatClient().StreamWith(updates);
            var conversation = new Conversation(client);

            var collected = new List<ChatResponseUpdate>();
            await foreach (var update in conversation.CompleteStreamingAsync(Chat.User("hi")))
            {
                collected.Add(update);
            }

            Assert.HasCount(2, collected);
            Assert.HasCount(2, conversation.Messages); // user + reassembled assistant
            Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
            Assert.AreEqual("Hello", conversation.Messages[1].Text);
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_ToolCallsSurfacedNotInvoked_EvenWhenAutoInvokeOn()
        {
            var invoked = 0;
            var tool = AIFunctionFactory.Create(() =>
            {
                invoked++;
                return "x";
            }, "echo");
            var updates = new[]
            {
                new ChatResponseUpdate(
                    ChatRole.Assistant,
                    new List<AIContent> { new FunctionCallContent("c1", "echo", new Dictionary<string, object?>()) })
                {
                    MessageId = "m1",
                },
            };
            var client = new FakeChatClient().StreamWith(updates);
            var conversation = new Conversation(client) { AutoInvokeTools = true };

            await foreach (var _ in conversation.CompleteStreamingAsync(Chat.User("hi"), Tools.With(tool)))
            {
            }

            Assert.AreEqual(0, invoked, "Streaming always uses manual tool mode; tools must not be invoked.");
            Assert.IsTrue(conversation.Messages[1].Contents.OfType<FunctionCallContent>().Any());
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_MidStreamFailure_DiscardsPartialAndRollsBack()
        {
            var updates = new[] { new ChatResponseUpdate(ChatRole.Assistant, "partial") { MessageId = "m1" } };
            var client = new FakeChatClient().StreamThenThrow(updates, new InvalidOperationException("boom"));
            var conversation = new Conversation(client);

            var collected = new List<ChatResponseUpdate>();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            {
                await foreach (var update in conversation.CompleteStreamingAsync(Chat.User("hi")))
                {
                    collected.Add(update);
                }
            });

            Assert.HasCount(1, collected); // the partial update was observed
            Assert.IsEmpty(conversation.Messages); // nothing appended, user rolled back
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_StreamSetupThrows_RollsBackUserMessage()
        {
            var client = new FakeChatClient();
            var conversation = new Conversation(client);

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            {
                await foreach (var _ in conversation.CompleteStreamingAsync(Chat.User("hi")))
                {
                }
            });

            Assert.IsEmpty(conversation.Messages);
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_Cancelled_RollsBackAndSurfacesCancellation()
        {
            var updates = new[]
            {
                new ChatResponseUpdate(ChatRole.Assistant, "a") { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, "b") { MessageId = "m1" },
            };
            var client = new FakeChatClient().StreamWith(updates);
            var conversation = new Conversation(client);
            using var cts = new CancellationTokenSource();

            await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            {
                await foreach (var update in conversation.CompleteStreamingAsync(Chat.User("hi"), null, cts.Token))
                {
                    cts.Cancel(); // cancel after the first update
                }
            });

            Assert.IsEmpty(conversation.Messages);
        }
    }
}