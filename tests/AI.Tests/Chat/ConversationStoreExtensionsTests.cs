using Simulacrum.AI.Chat;

namespace AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationStoreExtensionsTests
    {
        private static ConversationMetadata Meta(Guid id)
            => new(id, "Name", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, IsFavorite: false, IsArchived: false);

        [TestMethod]
        public async Task TryRenameAsync_HappyPath_ReturnsOkAndForwardsName()
        {
            var id = Guid.NewGuid();
            var store = new FakeStore(Meta(id));

            var result = await store.TryRenameAsync(id, "New Name");

            Assert.AreEqual(MutationResult.Ok, result);
            Assert.AreEqual("New Name", store.LastName);
            Assert.AreEqual(1, store.MutateCalls);
            Assert.AreEqual(1, store.MetadataReads);
        }

        [TestMethod]
        public async Task TrySetFlagsAsync_HappyPath_ForwardsBothFlags()
        {
            var id = Guid.NewGuid();
            var store = new FakeStore(Meta(id));

            var result = await store.TrySetFlagsAsync(id, isFavorite: true, isArchived: null);

            Assert.AreEqual(MutationResult.Ok, result);
            Assert.IsTrue(store.LastIsFavorite!.Value);
            Assert.IsNull(store.LastIsArchived);
        }

        [TestMethod]
        public async Task TryDeleteAsync_HappyPath_ReturnsOk()
        {
            var id = Guid.NewGuid();
            var store = new FakeStore(Meta(id));

            Assert.AreEqual(MutationResult.Ok, await store.TryDeleteAsync(id));
        }

        [TestMethod]
        public async Task Mutate_ConflictThenSuccess_RefetchesAndReturnsOk()
        {
            var id = Guid.NewGuid();
            var store = new FakeStore(Meta(id)) { ConflictsBeforeSuccess = 1 };

            var result = await store.TryRenameAsync(id, "New");

            Assert.AreEqual(MutationResult.Ok, result);
            Assert.AreEqual(2, store.MutateCalls); // proves the retry fired
            Assert.AreEqual(2, store.MetadataReads); // token refetched before the retry
        }

        [TestMethod]
        public async Task Mutate_PersistentConflict_ReturnsConflictAfterRetryBudgetExhausted()
        {
            var id = Guid.NewGuid();
            var store = new FakeStore(Meta(id)) { ConflictsBeforeSuccess = int.MaxValue };

            var result = await store.TryRenameAsync(id, "New");

            Assert.AreEqual(MutationResult.Conflict, result);
            Assert.AreEqual(2, store.MutateCalls); // attempted exactly twice, then gave up
        }

        [TestMethod]
        public async Task Mutate_MissingConversation_ReturnsNotFoundWithoutMutating()
        {
            var store = new FakeStore(metadata: null);

            var result = await store.TryDeleteAsync(Guid.NewGuid());

            Assert.AreEqual(MutationResult.NotFound, result);
            Assert.AreEqual(0, store.MutateCalls);
        }

        [TestMethod]
        public async Task Mutate_DeletedMidWrite_ReturnsNotFound()
        {
            var id = Guid.NewGuid();
            var store = new FakeStore(Meta(id)) { ThrowKeyNotFound = true };

            var result = await store.TryRenameAsync(id, "New");

            Assert.AreEqual(MutationResult.NotFound, result);
        }
    }
}