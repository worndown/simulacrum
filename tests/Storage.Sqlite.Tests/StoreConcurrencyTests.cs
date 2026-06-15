using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreConcurrencyTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task UpdateNameAsync_StaleToken_ThrowsConcurrencyConflict()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation();
        await store.CreateAsync(conversation);

        ConversationMetadata stale = (await store.GetConversationMetadataAsync(conversation.Id))!;

        // First write succeeds and advances the token.
        await store.UpdateNameAsync(conversation.Id, "First", stale.UpdatedAt);

        // Reusing the now-stale token must conflict.
        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(
            () => store.UpdateNameAsync(conversation.Id, "Second", stale.UpdatedAt));
    }

    [TestMethod]
    public async Task UpdateNameAsync_MissingConversation_ThrowsKeyNotFound()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();

        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(
            () => store.UpdateNameAsync(Guid.NewGuid(), "Nope", this.Time.GetUtcNow()));
    }

    [TestMethod]
    public async Task UpdateFlagsAsync_StaleToken_ThrowsConcurrencyConflict()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation();
        await store.CreateAsync(conversation);

        ConversationMetadata stale = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.UpdateFlagsAsync(conversation.Id, isFavorite: true, isArchived: null, stale.UpdatedAt);

        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(
            () => store.UpdateFlagsAsync(conversation.Id, isFavorite: null, isArchived: true, stale.UpdatedAt));
    }

    [TestMethod]
    public async Task DeleteAsync_StaleToken_ThrowsConcurrencyConflict()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation();
        await store.CreateAsync(conversation);

        ConversationMetadata stale = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.UpdateNameAsync(conversation.Id, "Renamed", stale.UpdatedAt);

        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(
            () => store.DeleteAsync(conversation.Id, stale.UpdatedAt));
    }

    [TestMethod]
    public async Task DeleteAsync_MissingConversation_ThrowsKeyNotFound()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();

        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(
            () => store.DeleteAsync(Guid.NewGuid(), this.Time.GetUtcNow()));
    }

    [TestMethod]
    public async Task AppendMessagesAsync_WrongIndex_ThrowsConcurrencyConflict()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(messages: [Build.User("only")]);
        await store.CreateAsync(conversation);

        // Actual next index is 1; asserting 0 simulates a writer that missed a prior append.
        await Assert.ThrowsExactlyAsync<ConcurrencyConflictException>(
            () => store.AppendMessagesAsync(conversation.Id, [Build.Assistant("late")], expectedNextOrderIndex: 0));
    }

    [TestMethod]
    public async Task AppendMessagesAsync_MissingConversation_ThrowsKeyNotFound()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();

        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(
            () => store.AppendMessagesAsync(Guid.NewGuid(), [Build.User("x")], expectedNextOrderIndex: 0));
    }

    [TestMethod]
    public async Task MetadataMutations_AdvanceTokenStrictly_EvenWithFrozenClock()
    {
        // Time is frozen, so strict advancement must come from the +1 tick fallback.
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation();
        await store.CreateAsync(conversation);

        DateTimeOffset t0 = (await store.GetConversationMetadataAsync(conversation.Id))!.UpdatedAt;
        await store.UpdateNameAsync(conversation.Id, "A", t0);
        DateTimeOffset t1 = (await store.GetConversationMetadataAsync(conversation.Id))!.UpdatedAt;
        await store.UpdateFlagsAsync(conversation.Id, isFavorite: true, isArchived: null, t1);
        DateTimeOffset t2 = (await store.GetConversationMetadataAsync(conversation.Id))!.UpdatedAt;

        Assert.IsTrue(t1 > t0);
        Assert.IsTrue(t2 > t1);
    }
}
