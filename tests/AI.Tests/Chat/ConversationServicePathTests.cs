using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationServicePathTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Creation_DefaultsToRoot(bool firstTurn)
        {
            using ConversationServiceHarness h = ConversationServiceHarness.Create(withSummarizer: false);
            FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("reply"));
            IConversationService service = h.Service;

            Guid id = await service.CreateConversationAsync(firstTurn ? client : null, firstTurn ? Chat.User("hi") : null);
            ConversationData? data = await h.Store.GetConversationAsync(id);
            ConversationMetadata? metadata = await h.GetMetadata(id);

            Assert.IsNotNull(data);
            Assert.IsNotNull(metadata);
            Assert.AreEqual(ConversationPath.Root, data.Path);
            Assert.AreEqual(ConversationPath.Root, metadata.Path);
            Assert.HasCount(firstTurn ? 2 : 0, data.Messages);
            Assert.AreEqual(firstTurn ? 1 : 0, client.CallCount);
            Assert.AreEqual(1, h.Store.CreateCalls);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task Creation_PreservesExplicitPathInPersistedDataAndMetadata(bool firstTurn)
        {
            const string path = "/ Space /Café/e\u0301/東京/😀/%_*";
            using ConversationServiceHarness h = ConversationServiceHarness.Create(withSummarizer: false);
            FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("reply"));
            IConversationService service = h.Service;
            using CancellationTokenSource cts = new();

            // Exercise the new positional path argument immediately before cancellation.
            Guid id = await service.CreateConversationAsync(
                firstTurn ? client : null, firstTurn ? Chat.User("hi") : null, null, path, cts.Token);
            ConversationData? data = await h.Store.GetConversationAsync(id);
            ConversationMetadata? metadata = await h.GetMetadata(id);

            Assert.IsNotNull(data);
            Assert.IsNotNull(metadata);
            Assert.IsTrue(string.Equals(path, data.Path, StringComparison.Ordinal));
            Assert.IsTrue(string.Equals(path, metadata.Path, StringComparison.Ordinal));
            Assert.IsNull(data.Name);
            Assert.HasCount(firstTurn ? 2 : 0, data.Messages);
            Assert.AreEqual(firstTurn ? 1 : 0, client.CallCount);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task InvalidCreationPaths_FailBeforeModelInvocationOrPersistence(bool firstTurn)
        {
            using ConversationServiceHarness h = ConversationServiceHarness.Create();
            FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("reply"));
            IConversationService service = h.Service;

            foreach (string? path in ConversationPathTests.InvalidPaths)
            {
                ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() => service.CreateConversationAsync(
                    client, firstTurn ? Chat.User("hi") : null, path: path!));
                Assert.AreEqual("path", exception.ParamName);
            }

            await h.Service.DrainNamingTasksAsync();
            Assert.AreEqual(0, client.CallCount);
            Assert.AreEqual(0, h.Store.CreateCalls);
            Assert.HasCount(0, h.Store.UsageRecords);
            Assert.AreEqual(0, h.Summarizer.CallCount);
        }

        [TestMethod]
        public async Task InvalidCreationPath_IsValidatedBeforeTheRequiredClient()
        {
            using ConversationServiceHarness h = ConversationServiceHarness.Create();

            ArgumentException exception = await Assert.ThrowsExactlyAsync<ArgumentException>(
                () => h.Service.CreateConversationAsync(null, Chat.User("hi"), path: "relative"));

            Assert.AreEqual("path", exception.ParamName);
            Assert.AreEqual(0, h.Store.CreateCalls);
        }

        [TestMethod]
        public async Task Rehydration_UsesThePersistedPathDuringContinuation()
        {
            const string path = "/ Persisted /Café/e\u0301/東京";
            using ConversationServiceHarness h = ConversationServiceHarness.Create(withSummarizer: false);
            Guid id = h.SeedConversation(name: "Saved title", messages: [Chat.User("earlier")], path: path);
            FakeChatClient client = new FakeChatClient().RespondWith(Chat.AssistantText("continued"));

            await h.Service.CompleteAsync(id, client, Chat.User("next"));
            ConversationData? data = await h.Store.GetConversationAsync(id);

            Assert.IsNotNull(data);
            Assert.IsTrue(string.Equals(path, data.Path, StringComparison.Ordinal));
            Assert.AreEqual("Saved title", data.Name);
            Assert.HasCount(3, data.Messages);
            Assert.AreEqual("continued", data.Messages[^1].Text);
        }

        [TestMethod]
        public async Task FailedFirstTurn_PersistsNothingAtAnExplicitPath()
        {
            using ConversationServiceHarness h = ConversationServiceHarness.Create();
            FakeChatClient client = new FakeChatClient().ThrowOnResponse(new InvalidOperationException("model failed"));

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => h.Service.CreateConversationAsync(client, Chat.User("hi"), path: "/nested/folder"));

            Assert.AreEqual(1, client.CallCount);
            Assert.AreEqual(0, h.Store.CreateCalls);
            Assert.HasCount(0, h.Store.UsageRecords);
            Assert.AreEqual(0, h.Summarizer.CallCount);
        }
    }
}
