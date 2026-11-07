using Microsoft.Extensions.AI;
using Simulacrum.AI;
using Simulacrum.AI.Chat;

namespace AI.Tests.Chat
{
    /// <summary>
    /// Auto-naming behaviour of <see cref="ConversationService"/>. Naming is fire-and-forget, so each
    /// test awaits <see cref="ConversationService.DrainNamingTasksAsync"/> to make the background work
    /// deterministic before asserting — covering both the success path and the skip/failure paths the
    /// <see cref="IConversationService.ConversationRenamed"/> event cannot observe.
    /// </summary>
    [TestClass]
    public sealed class ConversationServiceNamingTests
    {
        [TestMethod]
        public async Task Usage_SeparatesPublishersAndHostingServicesForTurnsAndSummaries()
        {
            using var h = ConversationServiceHarness.Create();
            h.Summarizer.ClientMetadata = new ChatClientMetadata("Azure");
            Guid id = h.SeedConversation();
            var client = new FakeChatClient { ProviderName = "OpenRouter", ModelInfo = new FakeModelInfo { Publisher = ModelPublishers.DeepSeek } }
                .RespondWith(Chat.AssistantText("ok", Chat.Usage(3, 5), "deepseek/custom-model"));
            await h.Service.CompleteAsync(id, client, Chat.User("hi"));
            await h.Service.DrainNamingTasksAsync();

            UsageRecord turn = h.Store.UsageRecords.Single(u => u.InputTokens == 3);
            UsageRecord summary = h.Store.UsageRecords.Single(u => u.InputTokens == 7);
            Assert.AreEqual("OpenRouter", turn.Provider);
            Assert.AreEqual(ModelPublishers.DeepSeek, turn.Publisher);
            Assert.AreEqual("deepseek/custom-model", turn.ModelId);
            Assert.AreEqual("Azure", summary.Provider);
            Assert.AreEqual(ModelPublishers.OpenAI, summary.Publisher);
        }

        [TestMethod]
        public async Task Usage_MissingMetadataKeepsProviderAndPublisherUnknownIndependently()
        {
            using var h = ConversationServiceHarness.Create();
            Guid id = h.SeedConversation();
            await h.Service.CompleteAsync(id, new FakeChatClient().RespondWith(Chat.AssistantText("ok", Chat.Usage(3, 5))), Chat.User("hi"));
            await h.Service.DrainNamingTasksAsync();
            Assert.AreEqual(ModelPublishers.Unknown, h.Store.UsageRecords.Single(u => u.InputTokens == 3).Publisher);
            Assert.AreEqual("Unknown", h.Store.UsageRecords.Single(u => u.InputTokens == 7).Provider);
        }

        [TestMethod]
        public async Task CompleteAsync_UnnamedConversation_AutoNamesFromFirstUserMessage()
        {
            using var h = ConversationServiceHarness.Create();
            var id = h.SeedConversation(name: null);
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));

            await h.Service.CompleteAsync(id, client, Chat.User("first user message"));
            await h.Service.DrainNamingTasksAsync();

            var metadata = await h.GetMetadata(id);
            Assert.AreEqual("Generated Title", metadata!.Name);
            Assert.AreEqual(1, h.Summarizer.CallCount);
            Assert.AreEqual("first user message", h.Summarizer.LastMessage!.Text);
        }

        [TestMethod]
        public async Task CompleteAsync_AlreadyNamed_DoesNotRenameOrCallSummarizer()
        {
            using var h = ConversationServiceHarness.Create();
            var id = h.SeedConversation(name: "Existing Title");
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));

            await h.Service.CompleteAsync(id, client, Chat.User("hi"));
            await h.Service.DrainNamingTasksAsync();

            var metadata = await h.GetMetadata(id);
            Assert.AreEqual("Existing Title", metadata!.Name);
            Assert.AreEqual(0, h.Summarizer.CallCount);
        }

        [TestMethod]
        public async Task CompleteAsync_SummarizerThrows_DrainsCleanlyAndLeavesConversationUnnamed()
        {
            using var h = ConversationServiceHarness.Create();
            h.Summarizer.FailWith = new InvalidOperationException("summarizer down");
            var id = h.SeedConversation(name: null);
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));

            await h.Service.CompleteAsync(id, client, Chat.User("hi"));

            // The naming task swallows the failure, so draining completes rather than faulting.
            await h.Service.DrainNamingTasksAsync();

            var metadata = await h.GetMetadata(id);
            Assert.IsNull(metadata!.Name);
            Assert.AreEqual(1, h.Summarizer.CallCount);
        }

        [TestMethod]
        public async Task CompleteAsync_NoSummarizerConfigured_NeverNames()
        {
            using var h = ConversationServiceHarness.Create(withSummarizer: false);
            var id = h.SeedConversation(name: null);
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));

            await h.Service.CompleteAsync(id, client, Chat.User("hi"));
            await h.Service.DrainNamingTasksAsync();

            var metadata = await h.GetMetadata(id);
            Assert.IsNull(metadata!.Name);
        }

        [TestMethod]
        public async Task CompleteAsync_AutoNames_RaisesConversationRenamedWithNewTitle()
        {
            using var h = ConversationServiceHarness.Create();
            var id = h.SeedConversation(name: null);
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));

            ConversationRenamedEventArgs? raised = null;
            h.Service.ConversationRenamed += (_, e) => raised = e;

            await h.Service.CompleteAsync(id, client, Chat.User("hi"));
            await h.Service.DrainNamingTasksAsync();

            Assert.IsNotNull(raised);
            Assert.AreEqual(id, raised!.ConversationId);
            Assert.AreEqual("Generated Title", raised.Name);
        }

        [TestMethod]
        public async Task CompleteAsync_ConcurrentTurnsOnSameConversation_NamesOnlyOnce()
        {
            using var h = ConversationServiceHarness.Create();

            // Park the in-flight naming task inside the summarizer so it stays registered as
            // "in progress" while the second turn runs — exercising the per-conversation dedupe.
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Summarizer.DelayCompletion = gate.Task;
            var id = h.SeedConversation(name: null);

            await h.Service.CompleteAsync(id, new FakeChatClient().RespondWith(Chat.AssistantText("a")), Chat.User("a"));
            await h.Service.CompleteAsync(id, new FakeChatClient().RespondWith(Chat.AssistantText("b")), Chat.User("b"));

            gate.SetResult();
            await h.Service.DrainNamingTasksAsync();

            Assert.AreEqual(1, h.Summarizer.CallCount);
            var metadata = await h.GetMetadata(id);
            Assert.AreEqual("Generated Title", metadata!.Name);
        }

        [TestMethod]
        public async Task CompleteStreamingAsync_UnnamedConversation_AutoNamesAfterStreamCompletes()
        {
            using var h = ConversationServiceHarness.Create();
            var id = h.SeedConversation(name: null);
            var client = new FakeChatClient().StreamWith(
                new ChatResponseUpdate(ChatRole.Assistant, "Hel") { MessageId = "m1" },
                new ChatResponseUpdate(ChatRole.Assistant, "lo") { MessageId = "m1" });

            await foreach (var _ in h.Service.CompleteStreamingAsync(id, client, Chat.User("hi")))
            {
            }

            await h.Service.DrainNamingTasksAsync();

            var metadata = await h.GetMetadata(id);
            Assert.AreEqual("Generated Title", metadata!.Name);
        }

        [TestMethod]
        public async Task CreateConversationAsync_WithInitialMessage_AutoNamesFromThatMessage()
        {
            using var h = ConversationServiceHarness.Create();
            var client = new FakeChatClient().RespondWith(Chat.AssistantText("ok"));

            var id = await h.Service.CreateConversationAsync(client, Chat.User("kick off"));
            await h.Service.DrainNamingTasksAsync();

            var metadata = await h.GetMetadata(id);
            Assert.AreEqual("Generated Title", metadata!.Name);
            Assert.AreEqual("kick off", h.Summarizer.LastMessage!.Text);
        }
    }
}
