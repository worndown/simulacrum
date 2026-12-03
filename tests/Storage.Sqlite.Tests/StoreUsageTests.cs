using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreUsageTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task RecordUsageAsync_AssignsIdAndTimestampWhenUnset()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        UsageRecord usage = new()
        {
            ConversationId = Guid.NewGuid(),
            TurnId = Guid.NewGuid(),
            Provider = "Anthropic",
            ModelId = "claude",
            ModelName = "claude",
            InputTokens = 5
        };

        await store.RecordUsageAsync(usage);

        IReadOnlyList<UsageRecord> stored = await store.GetUsageAsync(new UsageQuery { ConversationId = usage.ConversationId });
        Assert.AreEqual(1, stored.Count);
        Assert.AreNotEqual(Guid.Empty, stored[0].Id);
        Assert.AreEqual(this.Time.GetUtcNow(), stored[0].Timestamp);
        Assert.AreEqual(5, stored[0].InputTokens);
        Assert.AreEqual("Unknown", stored[0].Publisher);
    }

    [TestMethod]
    public async Task PublisherQuery_MatchesModelsAcrossProvidersAndCombinesFilters()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Guid conversation = Guid.NewGuid();
        UsageRecord openAI = this.NewUsage(conversation) with { Id = Guid.NewGuid(), Publisher = "openai" };
        UsageRecord azure = this.NewUsage(conversation, provider: "Azure") with { Id = Guid.NewGuid(), Publisher = "openai" };
        UsageRecord anthropic = this.NewUsage(conversation, provider: "Azure") with { Id = Guid.NewGuid(), Publisher = "anthropic" };
        await store.RecordUsageAsync(openAI);
        await store.RecordUsageAsync(azure);
        await store.RecordUsageAsync(anthropic);

        IReadOnlyList<UsageRecord> acrossProviders = await store.GetUsageAsync(new UsageQuery { Publisher = "openai", ModelId = "gpt-x" });
        CollectionAssert.AreEquivalent(new[] { openAI.Id, azure.Id }, acrossProviders.Select(u => u.Id).ToArray());
        Assert.IsTrue(acrossProviders.All(u => u.Publisher == "openai"));
        IReadOnlyList<UsageRecord> azureOnly = await store.GetUsageAsync(new UsageQuery { Publisher = "openai", Provider = "Azure" });
        Assert.AreEqual(azure.Id, azureOnly.Single().Id);
        Assert.AreEqual(0, (await store.GetUsageAsync(new UsageQuery { Publisher = "unknown" })).Count);
    }

    [TestMethod]
    public async Task GetUsageAsync_FiltersByCriteria()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Guid conversationA = Guid.NewGuid();
        Guid conversationB = Guid.NewGuid();
        Guid turn = Guid.NewGuid();
        UsageRecord first = this.NewUsage(conversationA, turn, provider: "OpenAI", modelId: "gpt-x") with { Id = Guid.NewGuid() };
        UsageRecord second = this.NewUsage(conversationA, provider: "Anthropic", modelId: "claude") with { Id = Guid.NewGuid() };
        UsageRecord third = this.NewUsage(conversationB, provider: "OpenAI", modelId: "gpt-x") with { Id = Guid.NewGuid() };
        await store.RecordUsageAsync(first);
        await store.RecordUsageAsync(second);
        await store.RecordUsageAsync(third);

        await AssertIds(new UsageQuery { ConversationId = conversationA }, first, second);
        await AssertIds(new UsageQuery { Provider = "OpenAI" }, first, third);
        await AssertIds(new UsageQuery { ModelId = "claude" }, second);
        await AssertIds(new UsageQuery { TurnId = turn }, first);
        await AssertIds(new UsageQuery(), first, second, third);
        await AssertIds(new UsageQuery { ConversationId = conversationA, Provider = "OpenAI" }, first);
        await AssertIds(new UsageQuery { ConversationId = conversationB, ModelId = "claude" });

        async Task AssertIds(UsageQuery query, params UsageRecord[] expected)
        {
            IReadOnlyList<UsageRecord> actual = await store.GetUsageAsync(query);
            CollectionAssert.AreEquivalent(expected.Select(record => record.Id).ToArray(),
                actual.Select(record => record.Id).ToArray());
        }
    }

    [TestMethod]
    public async Task GetUsageAsync_FiltersByTimeRange()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Guid conversation = Guid.NewGuid();

        DateTimeOffset early = this.Time.GetUtcNow();
        await store.RecordUsageAsync(this.NewUsage(conversation) with { Timestamp = early });

        this.Time.Advance(TimeSpan.FromHours(2));
        DateTimeOffset late = this.Time.GetUtcNow();
        await store.RecordUsageAsync(this.NewUsage(conversation) with { Timestamp = late });

        IReadOnlyList<UsageRecord> recent = await store.GetUsageAsync(new UsageQuery { From = early.AddHours(1) });
        Assert.AreEqual(1, recent.Count);
        Assert.AreEqual(late, recent[0].Timestamp);
    }

    [TestMethod]
    public async Task DeleteAsync_LeavesUsageRecords()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation conversation = this.NewConversation(messages: [Build.User("hi")]);
        await store.CreateAsync(conversation);
        await store.RecordUsageAsync(this.NewUsage(conversation.Id));

        ConversationMetadata meta = (await store.GetConversationMetadataAsync(conversation.Id))!;
        await store.DeleteAsync(conversation.Id, meta.UpdatedAt);

        Assert.IsNull(await store.GetConversationAsync(conversation.Id));
        IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(new UsageQuery { ConversationId = conversation.Id });
        Assert.AreEqual(1, usage.Count);
    }

    [TestMethod]
    public async Task DeleteMultipleAsync_RemovesAllRequested()
    {
        SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation a = this.NewConversation(name: "a");
        Conversation b = this.NewConversation(name: "b");
        await store.CreateAsync(a);
        await store.CreateAsync(b);
        Conversation kept = this.NewConversation(name: "kept", messages: [Build.User("keep this message")]);
        await store.CreateAsync(kept);

        await store.DeleteMultipleAsync([a.Id, b.Id]);

        Assert.IsNull(await store.GetConversationAsync(a.Id));
        Assert.IsNull(await store.GetConversationAsync(b.Id));
        ConversationData? surviving = await store.GetConversationAsync(kept.Id);
        Assert.IsNotNull(surviving);
        Assert.AreEqual("kept", surviving.Name);
        Assert.AreEqual("keep this message", surviving.Messages.Single().Text);
        CollectionAssert.AreEqual(new[] { kept.Id },
            (await store.GetConversationsAsync(new ConversationQuery())).Select(conversation => conversation.Id).ToArray());
    }

    private UsageRecord NewUsage(
        Guid conversationId,
        Guid? turnId = null,
        string provider = "OpenAI",
        string modelId = "gpt-x",
        int input = 10,
        int output = 20)
        => new()
        {
            ConversationId = conversationId,
            TurnId = turnId ?? Guid.NewGuid(),
            Provider = provider,
            ModelId = modelId,
            ModelName = modelId,
            Timestamp = this.Time.GetUtcNow(),
            InputTokens = input,
            OutputTokens = output
        };
}