using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Tests.Chat
{
    [TestClass]
    public sealed class ConversationStoreExtensionsTests
    {
        private static ConversationMetadata Meta(Guid id)
            => new(id, "Name", ConversationPath.Root, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, IsFavorite: false, IsArchived: false);

        [TestMethod]
        public async Task TryMoveAsync_ForwardsDestinationIdCurrentTokenAndCancellation()
        {
            Guid id = Guid.NewGuid();
            ConversationMetadata metadata = Meta(id) with { UpdatedAt = DateTimeOffset.UnixEpoch.AddHours(1) };
            FakeStore store = new(metadata);
            const string path = "/ Space /Café/e\u0301/東京";
            using CancellationTokenSource cts = new();

            Assert.AreEqual(MutationResult.Ok, await store.TryMoveAsync(id, path, cts.Token));

            CollectionAssert.AreEqual(new[] { id }, store.MetadataIds);
            CollectionAssert.AreEqual(new[] { ("move", id, metadata.UpdatedAt) }, store.Mutations);
            CollectionAssert.AreEqual(new[] { path }, store.MovePaths);
            CollectionAssert.AreEqual(new[] { cts.Token }, store.MetadataCancellationTokens);
            CollectionAssert.AreEqual(new[] { cts.Token }, store.MutationCancellationTokens);
            Assert.AreEqual(1, store.MutateCalls);
        }

        [TestMethod]
        public async Task TryMoveAsync_ConflictThenSuccess_UsesRefreshedTokenAndSameDestination()
        {
            Guid id = Guid.NewGuid();
            ConversationMetadata initial = Meta(id);
            ConversationMetadata refreshed = initial with { Path = "/concurrent-move", UpdatedAt = initial.UpdatedAt.AddTicks(1) };
            FakeStore store = new(initial) { ConflictsBeforeSuccess = 1, MetadataAfterConflict = refreshed };
            const string path = "/destination";
            using CancellationTokenSource cts = new();

            Assert.AreEqual(MutationResult.Ok, await store.TryMoveAsync(id, path, cts.Token));

            CollectionAssert.AreEqual(new[] { id, id }, store.MetadataIds);
            CollectionAssert.AreEqual(new[] { ("move", id, initial.UpdatedAt), ("move", id, refreshed.UpdatedAt) }, store.Mutations);
            CollectionAssert.AreEqual(new[] { path, path }, store.MovePaths);
            CollectionAssert.AreEqual(new[] { cts.Token, cts.Token }, store.MetadataCancellationTokens);
            CollectionAssert.AreEqual(new[] { cts.Token, cts.Token }, store.MutationCancellationTokens);
            Assert.AreEqual(2, store.MutateCalls);
            Assert.AreEqual(2, store.MetadataReads);
        }

        [TestMethod]
        public async Task TryMoveAsync_PersistentConflict_ReturnsConflictAfterExactlyOneRetry()
        {
            Guid id = Guid.NewGuid();
            ConversationMetadata initial = Meta(id);
            ConversationMetadata refreshed = initial with { UpdatedAt = initial.UpdatedAt.AddTicks(1) };
            FakeStore store = new(initial) { ConflictsBeforeSuccess = int.MaxValue, MetadataAfterConflict = refreshed };

            Assert.AreEqual(MutationResult.Conflict, await store.TryMoveAsync(id, "/destination"));

            Assert.AreEqual(2, store.MetadataReads);
            Assert.AreEqual(2, store.MutateCalls);
            CollectionAssert.AreEqual(new[] { ("move", id, initial.UpdatedAt), ("move", id, refreshed.UpdatedAt) }, store.Mutations);
        }

        [TestMethod]
        public async Task TryMoveAsync_MissingConversation_ReturnsNotFoundWithoutWriting()
        {
            FakeStore store = new(metadata: null);

            Assert.AreEqual(MutationResult.NotFound, await store.TryMoveAsync(Guid.NewGuid(), "/destination"));
            Assert.AreEqual(1, store.MetadataReads);
            Assert.AreEqual(0, store.MutateCalls);
        }

        [TestMethod]
        public async Task TryMoveAsync_DeletedDuringWrite_ReturnsNotFound()
        {
            Guid id = Guid.NewGuid();
            FakeStore store = new(Meta(id)) { ThrowKeyNotFound = true };

            Assert.AreEqual(MutationResult.NotFound, await store.TryMoveAsync(id, "/destination"));
            Assert.AreEqual(1, store.MetadataReads);
            Assert.AreEqual(1, store.MutateCalls);
        }

        [TestMethod]
        public async Task TryMoveAsync_DeletedAfterConflict_ReturnsNotFoundWithoutAnotherWrite()
        {
            Guid id = Guid.NewGuid();
            FakeStore store = new(Meta(id)) { ConflictsBeforeSuccess = 1, DisappearAfterConflict = true };

            Assert.AreEqual(MutationResult.NotFound, await store.TryMoveAsync(id, "/destination"));
            Assert.AreEqual(2, store.MetadataReads);
            Assert.AreEqual(1, store.MutateCalls);
        }

        [TestMethod]
        public void TryMoveAsync_InvalidPaths_FailBeforeReadingOrWriting()
        {
            Guid id = Guid.NewGuid();
            FakeStore store = new(Meta(id));

            foreach (string? path in ConversationPathTests.InvalidPaths)
            {
                Assert.Throws<ArgumentException>(() => store.TryMoveAsync(id, path!));
            }

            Assert.AreEqual(0, store.MetadataReads);
            Assert.AreEqual(0, store.MutateCalls);
        }

        [TestMethod]
        public async Task TryMoveAsync_Cancellation_PropagatesWithoutWriting()
        {
            Guid id = Guid.NewGuid();
            FakeStore store = new(Meta(id));
            using CancellationTokenSource cts = new();
            cts.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(() => store.TryMoveAsync(id, "/destination", cts.Token));

            CollectionAssert.AreEqual(new[] { cts.Token }, store.MetadataCancellationTokens);
            Assert.AreEqual(0, store.MutateCalls);
        }

        [TestMethod]
        public async Task TryMoveAsync_UnexpectedStoreError_PropagatesWithoutRetry()
        {
            Guid id = Guid.NewGuid();
            InvalidOperationException expected = new("folder operation rejected");
            FakeStore store = new(Meta(id)) { MutationException = expected };

            InvalidOperationException actual = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => store.TryMoveAsync(id, "/destination"));

            Assert.AreSame(expected, actual);
            Assert.AreEqual(1, store.MetadataReads);
            Assert.AreEqual(1, store.MutateCalls);
        }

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
            Guid id = Guid.NewGuid();
            ConversationMetadata metadata = Meta(id);
            FakeStore store = new(metadata);

            Assert.AreEqual(MutationResult.Ok, await store.TryDeleteAsync(id));

            CollectionAssert.AreEqual(new[] { id }, store.MetadataIds);
            CollectionAssert.AreEqual(new[] { ("delete", id, metadata.UpdatedAt) }, store.Mutations);
            Assert.AreEqual(1, store.MutateCalls);
        }

        [TestMethod]
        public async Task Mutate_ConflictThenSuccess_RefetchesAndReturnsOk()
        {
            Guid id = Guid.NewGuid();
            ConversationMetadata initial = Meta(id);
            ConversationMetadata refreshed = initial with { UpdatedAt = initial.UpdatedAt.AddTicks(1) };
            FakeStore store = new(initial)
            {
                ConflictsBeforeSuccess = 1,
                MetadataAfterConflict = refreshed
            };

            MutationResult result = await store.TryRenameAsync(id, "New");

            Assert.AreEqual(MutationResult.Ok, result);
            Assert.AreEqual("New", store.LastName);
            Assert.AreEqual(2, store.MutateCalls);
            Assert.AreEqual(2, store.MetadataReads);
            CollectionAssert.AreEqual(new[] { id, id }, store.MetadataIds);
            CollectionAssert.AreEqual(new[] { ("rename", id, initial.UpdatedAt), ("rename", id, refreshed.UpdatedAt) },
                store.Mutations);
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
