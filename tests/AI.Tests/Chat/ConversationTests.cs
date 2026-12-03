using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationTests
    {
        [TestMethod]
        public async Task CompleteAsync_SingleResponse_AppendsUserAndAssistantAndReturnsResponse()
        {
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("hello", Chat.Usage(3, 5), "gpt-x"));
            var conversation = new Conversation(client);

            var responses = await conversation.CompleteAsync(Chat.User("hi"));

            Assert.HasCount(1, responses);
            Assert.AreEqual("gpt-x", responses[0].ModelId);
            Assert.HasCount(2, conversation.Messages);
            Assert.AreEqual(ChatRole.User, conversation.Messages[0].Role);
            Assert.AreEqual(ChatRole.Assistant, conversation.Messages[1].Role);
            Assert.AreEqual("hello", conversation.Messages[1].Text);
        }

        [TestMethod]
        public async Task CompleteAsync_PassesConversationHistoryIncludingUserMessageToClient()
        {
            FakeChatClient client = new FakeChatClient()
                .RespondWith(Chat.AssistantText("first answer"))
                .RespondWith(Chat.AssistantText("second answer"));
            Conversation conversation = new(client);

            await conversation.CompleteAsync(Chat.User("first question"));
            await conversation.CompleteAsync(Chat.User("follow up"));

            Assert.AreEqual(2, client.CallCount);
            CollectionAssert.AreEqual(new[] { ChatRole.User, ChatRole.Assistant, ChatRole.User },
                client.Calls[1].Select(message => message.Role).ToArray());
            CollectionAssert.AreEqual(new[] { "first question", "first answer", "follow up" },
                client.Calls[1].Select(message => message.Text).ToArray());
        }

        [TestMethod]
        public async Task CompleteAsync_MultiMessageResponse_AppendsEachMessage()
        {
            var response = Chat.AssistantMessages(
                new ChatMessage(ChatRole.Assistant, "part1"),
                new ChatMessage(ChatRole.Assistant, "part2"));
            var client = new FakeChatClient().RespondWith(response);
            var conversation = new Conversation(client);

            await conversation.CompleteAsync(Chat.User("hi"));

            Assert.HasCount(3, conversation.Messages);
            Assert.AreEqual("part1", conversation.Messages[1].Text);
            Assert.AreEqual("part2", conversation.Messages[2].Text);
        }

        [TestMethod]
        public async Task CompleteAsync_AdvancesUpdatedAtFromTimeProvider_LeavingCreatedAtUnchanged()
        {
            var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var time = new FakeTimeProvider(start);
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));
            var conversation = new Conversation(client, time);

            Assert.AreEqual(start, conversation.CreatedAt);
            Assert.AreEqual(start, conversation.UpdatedAt);

            time.Advance(TimeSpan.FromMinutes(5));
            await conversation.CompleteAsync(Chat.User("hi"));

            Assert.AreEqual(start, conversation.CreatedAt);
            Assert.AreEqual(start.AddMinutes(5), conversation.UpdatedAt);
        }

        [TestMethod]
        public void Constructor_NullChatClient_Throws()
        {
            Assert.ThrowsExactly<ArgumentNullException>(() => new Conversation(null!));
        }

        [TestMethod]
        public void HydrationConstructor_RestoresMetadataAndMessages()
        {
            var id = Guid.NewGuid();
            var created = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var updated = created.AddHours(2);
            var existing = new[] { Chat.User("earlier"), new ChatMessage(ChatRole.Assistant, "reply") };

            var conversation = new Conversation(
                id, "Title", "/ Folder /Café/e\u0301/東京", created, updated, isFavorite: true, isArchived: false, existing, new FakeChatClient());

            Assert.AreEqual(id, conversation.Id);
            Assert.AreEqual("Title", conversation.Name);
            Assert.AreEqual("/ Folder /Café/e\u0301/東京", conversation.Path);
            Assert.AreEqual(created, conversation.CreatedAt);
            Assert.AreEqual(updated, conversation.UpdatedAt);
            Assert.IsTrue(conversation.IsFavorite);
            Assert.IsFalse(conversation.IsArchived);
            Assert.HasCount(2, conversation.Messages);
        }
    }
}
