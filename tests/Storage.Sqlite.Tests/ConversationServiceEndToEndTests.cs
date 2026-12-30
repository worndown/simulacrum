using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Core;
using Simulacrum.AI.Services;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class ConversationServiceEndToEndTests : SqliteStoreTestBase
{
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

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NestedCreation_ReopensAndContinuesWithExactPath(bool firstTurn)
    {
        const string folder = "/ Projects /東京/e\u0301/🦊%_*";
        string databasePath = this.NewDbPath();
        Guid id;
        using CancellationTokenSource cancellation = new();
        await using (ServiceProvider provider = this.BuildProvider(databasePath))
        {
            using IServiceScope scope = provider.CreateScope();
            IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
            FakeChatClient client = new FakeChatClient().RespondWith(Build.AssistantResponse("first answer"));

            // The path is the positional argument immediately before cancellation.
            id = await service.CreateConversationAsync(firstTurn ? client : null,
                firstTurn ? Build.User("first question") : null, null, folder, cancellation.Token);
            ConversationData data = (await provider.GetRequiredService<IConversationStore>().GetConversationAsync(id))!;
            Assert.AreEqual(folder, data.Path);
            Assert.HasCount(firstTurn ? 2 : 0, data.Messages);
            Assert.HasCount(firstTurn ? 1 : 0, client.Calls);
        }

        await using ServiceProvider reopened = this.BuildProvider(databasePath);
        using IServiceScope reopenedScope = reopened.CreateScope();
        IConversationStore store = reopened.GetRequiredService<IConversationStore>();
        FakeChatClient continuation = new FakeChatClient().RespondWith(Build.AssistantResponse("continued"));
        await reopenedScope.ServiceProvider.GetRequiredService<IConversationService>()
            .CompleteAsync(id, continuation, Build.User("next question"));
        ConversationData loaded = (await store.GetConversationAsync(id))!;
        Assert.AreEqual(folder, loaded.Path);
        Assert.AreEqual(folder, (await store.GetConversationMetadataAsync(id))!.Path);
        Assert.HasCount(firstTurn ? 4 : 2, loaded.Messages);
        Assert.AreEqual("continued", loaded.Messages[^1].Text);
        Assert.HasCount(firstTurn ? 3 : 1, continuation.Calls.Single());
        Assert.HasCount(1, await store.GetConversationsAsync(new ConversationQuery { Path = folder }));
        FakeChatClient streaming = new FakeChatClient().StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "answer") { MessageId = "reopened-stream" });
        await ConsumeStreamAsync(reopenedScope.ServiceProvider.GetRequiredService<IConversationService>(), id, streaming, "stream question", "answer");
        ConversationData streamed = (await store.GetConversationAsync(id))!;
        Assert.AreEqual(folder, streamed.Path);
        Assert.HasCount(firstTurn ? 6 : 4, streamed.Messages);
        Assert.AreEqual("answer", streamed.Messages[^1].Text);
        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    public async Task LoadedDomainObjects_RetainSnapshotPathsUntilReloaded()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        Conversation original = this.NewConversation(path: "/original/leaf");
        await store.CreateAsync(original);
        ConversationData snapshot = (await store.GetConversationAsync(original.Id))!;
        Conversation domain = this.Rehydrate(snapshot);

        await store.UpdatePathAsync(original.Id, "/moved/leaf", snapshot.UpdatedAt);
        ConversationData moved = (await store.GetConversationAsync(original.Id))!;
        Conversation movedDomain = this.Rehydrate(moved);
        await store.MoveFolderAsync("/moved", "/renamed");

        Assert.AreEqual("/original/leaf", original.Path);
        Assert.AreEqual("/original/leaf", snapshot.Path);
        Assert.AreEqual("/original/leaf", domain.Path);
        Assert.AreEqual("/moved/leaf", movedDomain.Path);
        ConversationData reloaded = (await store.GetConversationAsync(original.Id))!;
        Assert.AreEqual("/renamed/leaf", this.Rehydrate(reloaded).Path);
        Assert.IsTrue(reloaded.UpdatedAt > moved.UpdatedAt);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task MoveDuringContinuation_PreservesStoredLocationAndCompleteTurn(bool streaming, bool moveFolder)
    {
        string databasePath = this.NewDbPath();
        await using ServiceProvider provider = this.BuildProvider(databasePath);
        using IServiceScope scope = provider.CreateScope();
        IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
        IConversationStore store = provider.GetRequiredService<IConversationStore>();
        Guid id = await service.CreateConversationAsync(
            new FakeChatClient().RespondWith(Build.AssistantResponse("earlier answer")), Build.User("earlier question"), path: "/source/leaf");
        ConversationData snapshot = (await store.GetConversationAsync(id))!;
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeChatClient client = new FakeChatClient()
            .RespondWith(Build.AssistantResponse("new answer", new UsageDetails { InputTokenCount = 4, OutputTokenCount = 2 }))
            .StreamWith(
                new ChatResponseUpdate(ChatRole.Assistant, "new ") { MessageId = "streamed" },
                new ChatResponseUpdate(ChatRole.Assistant, "answer") { MessageId = "streamed" },
                new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 4, OutputTokenCount = 2 })]) { FinishReason = ChatFinishReason.Stop });
        client.BeforeResponse = async () =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };

        Task turn = streaming ? ConsumeStreamAsync(service, id, client) : service.CompleteAsync(id, client, Build.User("next question"));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using SqliteConversationStore other = await this.CreateStoreAsync(databasePath);
            if (moveFolder)
            {
                await other.MoveFolderAsync("/source", "/destination");
            }
            else
            {
                Assert.AreEqual(MutationResult.Ok, await other.TryMoveAsync(id, "/destination/leaf"));
            }

            Assert.AreEqual("/source/leaf", snapshot.Path);
            Assert.AreEqual("/destination/leaf", (await store.GetConversationMetadataAsync(id))!.Path);
        }
        finally
        {
            release.TrySetResult();
            await turn.WaitAsync(TimeSpan.FromSeconds(10));
        }

        ConversationData loaded = (await store.GetConversationAsync(id))!;
        Assert.AreEqual("/destination/leaf", loaded.Path);
        CollectionAssert.AreEqual(new[] { "earlier question", "earlier answer", "next question", "new answer" }, loaded.Messages.Select(m => m.Text).ToArray());
        Assert.AreEqual(snapshot.Messages[0].MessageId, loaded.Messages[0].MessageId);
        Assert.AreEqual(snapshot.Messages[1].MessageId, loaded.Messages[1].MessageId);
        Assert.HasCount(4, loaded.Messages.Select(m => m.MessageId).Distinct().ToArray());
        Assert.IsTrue(loaded.UpdatedAt > snapshot.UpdatedAt.AddTicks(1));
        CollectionAssert.AreEqual(new[] { "earlier question", "earlier answer", "next question" }, client.Calls.Single().Select(m => m.Text).ToArray());
        Assert.HasCount(1, await store.SearchAsync("new answer", new ConversationQuery { Path = "/destination", IncludeDescendants = true }));
        Assert.HasCount(0, await store.SearchRawAsync("new", new ConversationQuery { Path = "/source", IncludeDescendants = true }));
        UsageRecord usage = (await store.GetUsageAsync(new UsageQuery { ConversationId = id })).Single(u => u.InputTokens == 4);
        Assert.AreEqual(2, usage.OutputTokens);
        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    [DataRow("first-turn", false)]
    [DataRow("first-turn", true)]
    [DataRow("complete", false)]
    [DataRow("complete", true)]
    [DataRow("stream", false)]
    [DataRow("stream", true)]
    public async Task BackgroundNamingAfterMove_PreservesPathMessagesAndUsage(string creation, bool moveFolder)
    {
        string databasePath = this.NewDbPath();
        DelayedSummarizer summarizer = new();
        Guid id;
        await using (ServiceProvider provider = this.BuildProvider(databasePath, summarizer))
        {
            using IServiceScope scope = provider.CreateScope();
            ConversationService service = (ConversationService)scope.ServiceProvider.GetRequiredService<IConversationService>();
            IConversationStore store = provider.GetRequiredService<IConversationStore>();
            ConversationRenamedEventArgs? renamed = null;
            service.ConversationRenamed += (_, e) => renamed = e;
            FakeChatClient client = new FakeChatClient().RespondWith(Build.AssistantResponse("answer", new UsageDetails { InputTokenCount = 3 }))
                .StreamWith(new ChatResponseUpdate(ChatRole.Assistant, "answer") { MessageId = "answer" },
                    new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(new UsageDetails { InputTokenCount = 3 })]) { FinishReason = ChatFinishReason.Stop });
            try
            {
                id = await service.CreateConversationAsync(creation == "first-turn" ? client : null,
                    creation == "first-turn" ? Build.User("first question") : null, path: "/nested/original/leaf");
                if (creation == "complete")
                {
                    await service.CompleteAsync(id, client, Build.User("first question"));
                }
                else if (creation == "stream")
                {
                    await ConsumeStreamAsync(service, id, client, "first question", "answer");
                }

                await summarizer.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                ConversationData snapshot = (await store.GetConversationAsync(id))!;
                if (moveFolder)
                {
                    await store.MoveFolderAsync("/nested/original", "/named/final");
                }
                else
                {
                    await store.UpdatePathAsync(id, "/named/final/leaf", snapshot.UpdatedAt);
                }

                Assert.AreEqual("/nested/original/leaf", this.Rehydrate(snapshot).Path);
            }
            finally
            {
                summarizer.Release.TrySetResult();
                await service.DrainNamingTasksAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }

            ConversationData named = (await store.GetConversationAsync(id))!;
            Assert.AreEqual("/named/final/leaf", named.Path);
            Assert.AreEqual("Generated title", named.Name);
            Assert.IsNotNull(renamed);
            Assert.AreEqual(id, renamed.ConversationId);
            Assert.AreEqual("first question", summarizer.LastMessage!.Text);
            Assert.HasCount(2, named.Messages);
            Assert.HasCount(2, await store.GetUsageAsync(new UsageQuery { ConversationId = id }));
            UsageRecord namingUsage = (await store.GetUsageAsync(new UsageQuery { ConversationId = id, Publisher = "openai" })).Single();
            Assert.AreEqual("NamingProvider", namingUsage.Provider);
            Assert.AreEqual(7, namingUsage.InputTokens);
            Assert.IsNull(namingUsage.MessageId);
        }

        await using ServiceProvider reopened = this.BuildProvider(databasePath);
        ConversationData persisted = (await reopened.GetRequiredService<IConversationStore>().GetConversationAsync(id))!;
        Assert.AreEqual("/named/final/leaf", persisted.Path);
        Assert.AreEqual("Generated title", persisted.Name);
        await AssertForeignKeysAsync(databasePath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedOrCancelledFirstTurn_DoesNotCreateNestedFolders(bool cancel)
    {
        await using ServiceProvider provider = this.BuildProvider(this.NewDbPath());
        using IServiceScope scope = provider.CreateScope();
        using CancellationTokenSource cancellation = new();
        FakeChatClient client = new FakeChatClient().RespondWith(Build.AssistantResponse("unused"));
        client.BeforeResponse = () =>
        {
            if (!cancel)
            {
                throw new InvalidOperationException("model failed");
            }

            cancellation.Cancel();
            return Task.CompletedTask;
        };
        IConversationService service = scope.ServiceProvider.GetRequiredService<IConversationService>();
        Func<Task> create = () => service.CreateConversationAsync(client, Build.User("question"), null, "/uncommitted/nested", cancellation.Token);
        if (cancel)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(create);
        }
        else
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(create);
        }

        IConversationStore store = provider.GetRequiredService<IConversationStore>();
        Assert.HasCount(0, await store.GetFoldersAsync(recursive: true));
        Assert.HasCount(0, await store.GetConversationsAsync(new ConversationQuery()));
        Assert.HasCount(0, await store.GetUsageAsync(new UsageQuery()));
    }

    private static async Task ConsumeStreamAsync(IConversationService service, Guid id, IChatClient client,
        string question = "next question", string expectedText = "new answer")
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in service.CompleteStreamingAsync(id, client, Build.User(question)))
        {
            updates.Add(update);
        }

        Assert.AreEqual(expectedText, string.Concat(updates.Select(u => u.Text)));
    }

    private ServiceProvider BuildProvider(string databasePath, ISummarizer? summarizer = null)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(this.Time);
        if (summarizer is not null)
        {
            services.AddSingleton(summarizer);
        }

        services.AddSqliteConversations(databasePath);
        return services.BuildServiceProvider();
    }

    private Conversation Rehydrate(ConversationData data) => new(
        data.Id, data.Name, data.Path, data.CreatedAt, data.UpdatedAt, data.IsFavorite, data.IsArchived,
        data.Messages, DummyClient, this.Time);

    private sealed class DelayedSummarizer : ISummarizer
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ChatMessage? LastMessage { get; private set; }

        public async Task<SummaryResponse<string>> GenerateConversationNameAsync(ChatMessage userMessage)
        {
            this.LastMessage = userMessage;
            this.Started.TrySetResult();
            await this.Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return new SummaryResponse<string>("Generated title", new UsageDetails { InputTokenCount = 7, OutputTokenCount = 4 },
                new ModelInfo("naming-model")
                {
                    Publisher = "openai",
                    Name = "Naming model",
                    MaxOutputTokens = 100,
                    ContextLength = 1000,
                    InputModality = Modalities.Text,
                    OutputModality = Modalities.Text,
                    Capabilities = new ModelCapabilities { Chat = true, Functions = false },
                    Reasoning = ReasoningCapabilities.None
                },
                new ChatClientMetadata("NamingProvider"));
        }
    }
}