using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Context;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalConfigurationTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SqliteDefaults_AliasOneLazyBackendAndExplicitBeginOptsIn(bool sqlite)
    {
        string path = this.NewDbPath();
        ServiceCollection services = this.Services();
        if (sqlite)
        {
            services.AddSqliteConversations(path);
        }
        else
        {
            services.AddConversations();
        }

        await using ServiceProvider app = services.BuildServiceProvider();
        ToolExecutionJournalOptions options = app.GetRequiredService<ToolExecutionJournalOptions>();
        Assert.IsFalse(options.Enabled);
        Assert.AreEqual(TimeSpan.FromSeconds(5), options.CleanupTimeout);
        Assert.AreSame(this.Time, app.GetRequiredService<TimeProvider>());
        Assert.IsNotNull(app.GetRequiredService<IToolExecutor>());
        if (!sqlite)
        {
            Assert.IsNull(app.GetService<ToolExecutionJournal>());
            Assert.IsFalse(File.Exists(path));
            return;
        }

        SqliteConversationStore store = app.GetRequiredService<SqliteConversationStore>();
        Assert.AreSame(store, app.GetRequiredService<IConversationStore>());
        Assert.AreSame(store, app.GetRequiredService<IToolExecutionJournalStore>());
        Assert.AreSame(store, app.GetRequiredService<IJournaledConversationCommitStore>());
        Assert.AreSame(store, app.GetRequiredService<IJournalOrphanMaintenanceStore>());
        Assert.AreSame(store.Journal, app.GetRequiredService<ToolExecutionJournal>());
        using IServiceScope lifetime = app.CreateScope();
        IConversationService service = lifetime.ServiceProvider.GetRequiredService<IConversationService>();
        Assert.IsFalse(File.Exists(path), "Registration and service construction must not initialize the database.");
        Guid legacy = await service.CreateConversationAsync(new FakeChatClient().RespondWith(Build.AssistantResponse("legacy")), Build.User("question"));
        Assert.HasCount(0, (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Completed))).Records);
        await using IConversationTurn turn = await service.BeginTurnAsync(new ConversationTurnRequest(legacy, Build.User("explicit")),
            new FakeChatClient().RespondWith(Build.AssistantResponse("finished")));
        await turn.GenerateResponseAsync();
        await turn.CommitAsync();
        Assert.AreEqual(ExecutionTurnStatus.Completed, (await store.Journal.GetReviewAsync(turn.TurnId))!.Status);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OptIn_EitherRegistrationOrderPreservesContextAndSnapshotsConfiguration(bool journalFirst)
    {
        string path = this.NewDbPath();
        ServiceCollection services = this.Services();
        IChatContextBuilder builder = new ContextBuilder([]);
        services.AddSingleton(builder);
        ToolExecutionJournalOptions? configured = null;

        void Configure(ToolExecutionJournalOptions options)
        {
            configured = options;
            options.OwnerId = "application-instance";
            options.CleanupTimeout = TimeSpan.FromSeconds(2);
        }

        if (journalFirst)
        {
            services.AddToolExecutionJournaling(Configure);
        }

        services.AddSqliteConversations(path);
        if (!journalFirst)
        {
            services.AddToolExecutionJournaling(Configure);
        }

        configured!.OwnerId = "changed-after-registration";
        configured.CleanupTimeout = TimeSpan.Zero;
        await using ServiceProvider app = services.BuildServiceProvider();
        Assert.AreSame(builder, app.GetRequiredService<IChatContextBuilder>());
        ToolExecutionJournalOptions registered = app.GetRequiredService<ToolExecutionJournalOptions>();
        Assert.IsTrue(registered.Enabled);
        Assert.AreEqual("application-instance", registered.OwnerId);
        Assert.AreEqual(TimeSpan.FromSeconds(2), registered.CleanupTimeout);
        using IServiceScope first = app.CreateScope();
        using IServiceScope second = app.CreateScope();
        IConversationService service = first.ServiceProvider.GetRequiredService<IConversationService>();
        Assert.AreNotSame(service, second.ServiceProvider.GetRequiredService<IConversationService>());
        Assert.IsFalse(File.Exists(path));
        Guid id = await service.CreateConversationAsync(new FakeChatClient().RespondWith(Build.AssistantResponse("finished")), Build.User("question"));
        ExecutionReviewRecord review = (await app.GetRequiredService<ToolExecutionJournal>()
            .QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: ExecutionTurnStatus.Completed))).Records.Single();
        Assert.AreEqual("application-instance", review.OwnerId);
        FakeChatClient streaming = new FakeChatClient().StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "legacy stream"));
        await foreach (ChatResponseUpdate _ in service.CompleteStreamingAsync(id, streaming, Build.User("stream")))
        {
        }

        Assert.HasCount(1, (await app.GetRequiredService<ToolExecutionJournal>()
            .QueryReviewsAsync(new ExecutionReviewQuery(ConversationId: id, Status: ExecutionTurnStatus.Completed))).Records);
        Assert.HasCount(1, streaming.Calls);
    }

    [TestMethod]
    public async Task CustomStoreAndFacade_ArePreservedAndEnabledMismatchFailsBeforeModelOrToolEntry()
    {
        using SqliteConversationStore first = await this.CreateStoreAsync();
        using SqliteConversationStore second = await this.CreateStoreAsync();
        foreach (bool custom in new[] { false, true })
        {
            ServiceCollection services = this.Services();

            // This wrapper supplies the public history port, but exposes no atomic capability.
            services.AddSingleton<IConversationStore>(custom ? new PublicHistoryStore(first) : first);
            services.AddSingleton(second.Journal);
            services.AddSqliteConversations(this.NewDbPath());
            services.AddToolExecutionJournaling();
            await using ServiceProvider app = services.BuildServiceProvider();
            Assert.AreSame(second.Journal, app.GetRequiredService<ToolExecutionJournal>());
            Assert.AreEqual(custom, app.GetRequiredService<IConversationStore>() is PublicHistoryStore);
            FakeChatClient client = new FakeChatClient().RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("call", "echo")])));
            int entries = 0;
            ChatOptions options = new()
            {
                Tools =
                [
                    new JournalConversationFunction(_ =>
                    {
                        entries++;
                        return ValueTask.FromResult<object?>("value");
                    })
                ]
            };
            IConversationService service = app.GetRequiredService<IConversationService>();
            if (custom)
            {
                await Assert.ThrowsAsync<NotSupportedException>(() => service.CreateConversationAsync(client, Build.User("question"), options));
            }
            else
            {
                await Assert.ThrowsAsync<ArgumentException>(() => service.CreateConversationAsync(client, Build.User("question"), options));
            }

            Assert.HasCount(0, client.Calls);
            Assert.AreEqual(0, entries);
            Assert.HasCount(0, (await first.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
            Assert.HasCount(0, (await second.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
        }

        ServiceCollection disabled = this.Services();
        disabled.AddSingleton<IConversationStore>(new PublicHistoryStore(first));
        disabled.AddConversations();
        disabled.AddToolExecutionJournaling(o => o.Enabled = false);
        await using ServiceProvider legacy = disabled.BuildServiceProvider();
        Guid id = await legacy.GetRequiredService<IConversationService>().CreateConversationAsync(
            new FakeChatClient().RespondWith(Build.AssistantResponse("legacy")), Build.User("question"));
        Assert.IsNotNull(await first.GetConversationAsync(id));
        Assert.HasCount(0, (await first.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
    }

    [TestMethod]
    public void Options_RejectInvalidCleanupAndOwnerWithoutRegisteringABackend()
    {
        foreach (TimeSpan timeout in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), Timeout.InfiniteTimeSpan, TimeSpan.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => this.Services().AddToolExecutionJournaling(o => o.CleanupTimeout = timeout));
        }

        Assert.Throws<ArgumentException>(() => this.Services().AddToolExecutionJournaling(o => o.OwnerId = " "));
        ServiceCollection services = this.Services();
        services.AddToolExecutionJournaling();
        using ServiceProvider app = services.BuildServiceProvider();
        Assert.IsNull(app.GetService<IConversationStore>());
        Assert.IsNull(app.GetService<ToolExecutionJournal>());
    }

    [TestMethod]
    public async Task RawScope_CapturesOptionsAndUsesOneDefaultOwnerWithoutHotReload()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        ToolExecutionJournalOptions options = new() { OwnerId = "original", CleanupTimeout = TimeSpan.FromSeconds(1) };
        await using JournaledTurnScope scope = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("question")], journalOptions: options);
        options.OwnerId = "changed";
        options.CleanupTimeout = TimeSpan.Zero;
        await scope.AbortAsync();
        Assert.AreEqual("original", (await store.Journal.GetReviewAsync(scope.TurnId))!.OwnerId);
        await using JournaledTurnScope one = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("one")]);
        await using JournaledTurnScope two = await JournaledTurnScope.BeginAsync(store.Journal, [Build.User("two")]);
        Assert.AreEqual(one.OwnerId, two.OwnerId);
        Assert.IsFalse(string.IsNullOrWhiteSpace(one.OwnerId));
    }

    private ServiceCollection Services()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(this.Time);
        return services;
    }
}