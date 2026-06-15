using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class ConversationServiceEndToEndTests : SqliteStoreTestBase
{
    private ServiceProvider BuildProvider(string databasePath)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSqliteConversations(databasePath);
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public async Task AddSqliteConversations_CreateConversation_PersistsMessagesAndUsage()
    {
        await using ServiceProvider provider = this.BuildProvider(this.NewDbPath());

        FakeChatClient client = new FakeChatClient().RespondWith(
            Build.AssistantResponse("hello!", new UsageDetails { InputTokenCount = 3, OutputTokenCount = 5 }));

        Guid conversationId;
        using (IServiceScope scope = provider.CreateScope())
        {
            IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
            conversationId = await service.CreateConversationAsync(client, Build.User("hi"));
        }

        IConversationStore store = provider.GetRequiredService<IConversationStore>();

        ConversationData? loaded = await store.GetConversationAsync(conversationId);
        Assert.IsNotNull(loaded);
        Assert.AreEqual(2, loaded.Messages.Count);
        Assert.AreEqual("hi", loaded.Messages[0].Text);
        Assert.AreEqual("hello!", loaded.Messages[1].Text);

        IReadOnlyList<UsageRecord> usage = await store.GetUsageAsync(new UsageQuery { ConversationId = conversationId });
        Assert.AreEqual(1, usage.Count);
        Assert.AreEqual(3, usage[0].InputTokens);
        Assert.AreEqual("TestProvider", usage[0].Provider);
    }

    [TestMethod]
    public async Task CompleteAsync_AppendsTurnToPersistedConversation()
    {
        await using ServiceProvider provider = this.BuildProvider(this.NewDbPath());

        FakeChatClient client = new FakeChatClient()
            .RespondWith(Build.AssistantResponse("first answer"))
            .RespondWith(Build.AssistantResponse("second answer"));

        Guid id;
        using (IServiceScope scope = provider.CreateScope())
        {
            IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
            id = await service.CreateConversationAsync(client, Build.User("q1"));

            IReadOnlyList<ChatResponse> responses = await service.CompleteAsync(id, client, Build.User("q2"));
            Assert.AreEqual(1, responses.Count);
        }

        IConversationStore store = provider.GetRequiredService<IConversationStore>();
        ConversationData? loaded = await store.GetConversationAsync(id);

        Assert.IsNotNull(loaded);
        Assert.AreEqual(4, loaded.Messages.Count);
        Assert.AreEqual("q2", loaded.Messages[2].Text);
        Assert.AreEqual("second answer", loaded.Messages[3].Text);
    }
}
