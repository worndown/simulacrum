using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreListingAndSearchTests : SqliteStoreTestBase
{
    private async Task<Guid> SeedAsync(
        SqliteConversationStore store,
        string? name,
        bool isFavorite = false,
        bool isArchived = false,
        params ChatMessage[] messages)
    {
        Conversation conversation = this.NewConversation(name, messages, isFavorite, isArchived);
        await store.CreateAsync(conversation);
        this.Time.Advance(TimeSpan.FromSeconds(1));
        return conversation.Id;
    }

    [TestMethod]
    public async Task GetConversationsAsync_SortsByNameAscending()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        await this.SeedAsync(store, "Cherry");
        await this.SeedAsync(store, "Apple");
        await this.SeedAsync(store, "Banana");

        IReadOnlyList<ConversationMetadata> result = await store.GetConversationsAsync(
            new ConversationQuery { SortBy = ConversationSortField.Name, Direction = SortDirection.Ascending });

        CollectionAssert.AreEqual(
            new[] { "Apple", "Banana", "Cherry" },
            result.Select(c => c.Name).ToArray());
    }

    [TestMethod]
    public async Task GetConversationsAsync_DefaultSortsByUpdatedAtDescending()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Guid first = await this.SeedAsync(store, "first");
        Guid second = await this.SeedAsync(store, "second");
        Guid third = await this.SeedAsync(store, "third");
        ConversationMetadata original = (await store.GetConversationMetadataAsync(first))!;
        await store.UpdateNameAsync(first, "first updated", original.UpdatedAt);

        IReadOnlyList<ConversationMetadata> result = await store.GetConversationsAsync(new ConversationQuery());

        CollectionAssert.AreEqual(new[] { first, third, second }, result.Select(conversation => conversation.Id).ToArray());
        Assert.AreEqual("first updated", result[0].Name);
        Assert.AreEqual(original.CreatedAt, result[0].CreatedAt);
        Assert.IsTrue(result[0].UpdatedAt > result[1].UpdatedAt);
    }

    [TestMethod]
    public async Task GetConversationsAsync_AppliesOffsetAndLimit()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        await this.SeedAsync(store, "Apple");
        await this.SeedAsync(store, "Banana");
        await this.SeedAsync(store, "Cherry");

        IReadOnlyList<ConversationMetadata> page = await store.GetConversationsAsync(new ConversationQuery
        {
            SortBy = ConversationSortField.Name,
            Direction = SortDirection.Ascending,
            Offset = 1,
            Limit = 1,
        });

        Assert.AreEqual(1, page.Count);
        Assert.AreEqual("Banana", page[0].Name);
    }

    [TestMethod]
    public async Task GetConversationsAsync_FiltersByFlags()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Guid active = await this.SeedAsync(store, "active");
        Guid favorite = await this.SeedAsync(store, "favorite", isFavorite: true);
        Guid archived = await this.SeedAsync(store, "archived", isArchived: true);

        IReadOnlyList<ConversationMetadata> activeOnly = await store.GetConversationsAsync(
            new ConversationQuery { Filter = ConversationFilter.Active });
        CollectionAssert.AreEquivalent(new[] { active, favorite }, activeOnly.Select(c => c.Id).ToArray());

        IReadOnlyList<ConversationMetadata> favorites = await store.GetConversationsAsync(
            new ConversationQuery { Filter = ConversationFilter.Favorites });
        CollectionAssert.AreEquivalent(new[] { favorite }, favorites.Select(c => c.Id).ToArray());

        IReadOnlyList<ConversationMetadata> archivedOnly = await store.GetConversationsAsync(
            new ConversationQuery { Filter = ConversationFilter.Archived });
        CollectionAssert.AreEquivalent(new[] { archived }, archivedOnly.Select(c => c.Id).ToArray());

        IReadOnlyList<ConversationMetadata> all = await store.GetConversationsAsync(
            new ConversationQuery { Filter = ConversationFilter.All });
        Assert.AreEqual(3, all.Count);
    }

    [TestMethod]
    public async Task SearchAsync_FindsByMessageText()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Guid match = await this.SeedAsync(store, "Animals", messages: [Build.User("the quick brown fox")]);
        await this.SeedAsync(store, "Other", messages: [Build.User("nothing relevant here")]);

        IReadOnlyList<ConversationMetadata> result = await store.SearchAsync("brown", new ConversationQuery());

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(match, result[0].Id);
    }

    [TestMethod]
    public async Task SearchAsync_FindsByTitle()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Guid match = await this.SeedAsync(store, "Quarterly Budget Review");
        await this.SeedAsync(store, "Vacation Plans");

        IReadOnlyList<ConversationMetadata> result = await store.SearchAsync("budget", new ConversationQuery());

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(match, result[0].Id);
    }

    [TestMethod]
    public async Task SearchAsync_FindsTitleSetByRename()
    {
        // Exercises the UPDATE-OF-Name FTS trigger (the auto-naming path).
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(messages: [Build.User("hello")]);
        await store.CreateAsync(conversation);
        ConversationMetadata meta = (await store.GetConversationMetadataAsync(conversation.Id))!;

        await store.UpdateNameAsync(conversation.Id, "Penguins of Madagascar", meta.UpdatedAt);

        IReadOnlyList<ConversationMetadata> result = await store.SearchAsync("penguins", new ConversationQuery());
        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(conversation.Id, result[0].Id);
    }

    [TestMethod]
    public async Task SearchAsync_TreatsOperatorsAsLiteralPhrase()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        await this.SeedAsync(store, "Greeting", messages: [Build.User("hello world")]);

        // As a quoted literal phrase, "hello OR zzz" never matches "hello world" — operators are inert.
        IReadOnlyList<ConversationMetadata> result = await store.SearchAsync("hello OR zzz", new ConversationQuery());

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public async Task SearchAsync_EmptyText_ReturnsEmpty()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        await this.SeedAsync(store, "Greeting", messages: [Build.User("hello world")]);

        IReadOnlyList<ConversationMetadata> result = await store.SearchAsync("   ", new ConversationQuery());

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public async Task SearchRawAsync_SupportsOrOperator()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Guid left = await this.SeedAsync(store, "Greeting", messages: [Build.User("hello world")]);
        Guid right = await this.SeedAsync(store, "Other match", messages: [Build.User("zzz appears here")]);
        await this.SeedAsync(store, "Control", messages: [Build.User("unrelated text")]);

        IReadOnlyList<ConversationMetadata> result = await store.SearchRawAsync("hello OR zzz", new ConversationQuery());

        CollectionAssert.AreEquivalent(new[] { left, right }, result.Select(conversation => conversation.Id).ToArray());
    }

    [TestMethod]
    public async Task SearchRawAsync_MalformedExpression_ThrowsArgumentException()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        await this.SeedAsync(store, "Greeting", messages: [Build.User("hello world")]);

        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => store.SearchRawAsync("\"", new ConversationQuery()));
    }

    [TestMethod]
    public async Task SearchAsync_RespectsFilter()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        await this.SeedAsync(store, "Archived budget", isArchived: true, messages: [Build.User("budget figures")]);

        IReadOnlyList<ConversationMetadata> active = await store.SearchAsync(
            "budget", new ConversationQuery { Filter = ConversationFilter.Active });
        Assert.AreEqual(0, active.Count);

        IReadOnlyList<ConversationMetadata> all = await store.SearchAsync(
            "budget", new ConversationQuery { Filter = ConversationFilter.All });
        Assert.AreEqual(1, all.Count);
    }
}
