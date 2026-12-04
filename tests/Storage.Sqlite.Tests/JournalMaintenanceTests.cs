using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalMaintenanceTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task SingleTurnPurge_DeletesOnlyItsAttemptsAndPreservesHistoryUsageAndOtherJournals()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation conversation = this.NewConversation(messages: [Build.User("historyword")]);
        await store.CreateAsync(conversation);
        await store.RecordUsageAsync(new UsageRecord { ConversationId = conversation.Id, InputTokens = 5 });
        ExecutionTurnRecord target = await this.Seed(store, conversation.Id);
        ExecutionTurnRecord retained = await this.Seed(store, conversation.Id);
        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path);
        await store.Journal.PurgeAsync((await store.Journal.GetReviewAsync(target.Identity.TurnId))!);
        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in before.Keys.Where(t => t is not "ExecutionTurns" and not "ToolExecutions"))
        {
            Assert.AreEqual(before[table], after[table]);
        }

        await using ConversationDbContext db = JournalLedgerTests.OpenContext(path);
        Assert.AreEqual(1, await db.ExecutionTurns.CountAsync());
        Assert.AreEqual(1, await db.ToolExecutions.CountAsync());
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        Assert.IsNull(await reopened.Journal.GetReviewAsync(target.Identity.TurnId));
        Assert.IsNotNull(await reopened.Journal.GetReviewAsync(retained.Identity.TurnId));
        Assert.HasCount(1, await reopened.SearchAsync("historyword", new ConversationQuery()));
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    [DataRow("single")]
    [DataRow("bulk")]
    [DataRow("recursive-folder")]
    public async Task HistoryDeletion_PreservesJournalUntilExplicitOrphanSweep(string deletion)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation first = this.NewConversation(messages: [Build.User("historyword")], path: "/folder/child");
        Conversation second = this.NewConversation(messages: [Build.User("historyword")], path: "/folder/child/deep");
        Conversation survivor = this.NewConversation(messages: [Build.User("survivorword")], path: "/survivor");
        foreach (Conversation conversation in new[] { first, second, survivor })
        {
            await store.CreateAsync(conversation);
        }

        await store.RecordUsageAsync(new UsageRecord { ConversationId = first.Id, InputTokens = 9 });
        ExecutionTurnRecord turn = await this.Seed(store, first.Id);
        ExecutionTurnRecord otherTurn = await this.Seed(store, second.Id);
        ExecutionTurnRecord extant = await this.Seed(store, survivor.Id);
        ExecutionReviewRecord before = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        switch (deletion)
        {
            case "single": await store.DeleteAsync(first.Id, first.UpdatedAt); break;
            case "bulk": await store.DeleteMultipleAsync([first.Id, second.Id]); break;
            case "recursive-folder": await store.DeleteFolderAsync("/folder", true); break;
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord retained = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(before.ExecutionVersion, retained.ExecutionVersion);
        Assert.AreEqual(before.UpdatedAt, retained.UpdatedAt);
        Assert.AreEqual(before.Attempts.Single().AttemptId, retained.Attempts.Single().AttemptId);
        Assert.AreEqual(ToolObservation.OutcomeUnknown, retained.Attempts.Single().Observation);
        Assert.HasCount(0, await reopened.SearchAsync("journalonly", new ConversationQuery()));
        Dictionary<string, string> rowsBeforeSweep = await JournalTransactionTests.ReadRowsAsync(path);
        JournalPurgeResult result = await reopened.Journal.PurgeOrphanedAsync();
        Assert.AreEqual(deletion == "single" ? 1L : 2L, result.PurgedTurns);
        Assert.AreEqual(result.PurgedTurns, result.PurgedToolExecutions);
        Assert.IsNull(await reopened.Journal.GetReviewAsync(turn.Identity.TurnId));
        Assert.IsNotNull(await reopened.Journal.GetReviewAsync(extant.Identity.TurnId));
        Assert.AreEqual(deletion == "single", await reopened.Journal.GetReviewAsync(otherTurn.Identity.TurnId) is not null);
        Dictionary<string, string> rowsAfterSweep = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in rowsBeforeSweep.Keys.Where(t => t is not "ExecutionTurns" and not "ToolExecutions"))
        {
            Assert.AreEqual(rowsBeforeSweep[table], rowsAfterSweep[table], $"Orphan cleanup changed {table}.");
        }

        Assert.HasCount(1, await reopened.SearchAsync("survivorword", new ConversationQuery()));
        Assert.HasCount(1, await reopened.GetUsageAsync(new UsageQuery()));
        Assert.AreEqual(new JournalPurgeResult(0, 0, 0), await reopened.Journal.PurgeOrphanedAsync());
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task OrphanSweep_UsesStrictCutoffSkipsActiveAndExcludesRawInMemoryAndExistingConversations()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation extant = this.NewConversation();
        await store.CreateAsync(extant);
        ExecutionTurnRecord failedCreate = await this.Seed(store, Guid.NewGuid());
        ExecutionTurnRecord active = await this.Seed(store, Guid.NewGuid(), active: true);
        ExecutionTurnRecord raw = await this.Seed(store, Guid.NewGuid(), mode: ExecutionPersistenceMode.Raw);
        ExecutionTurnRecord inMemory = await this.Seed(store, Guid.NewGuid(), mode: ExecutionPersistenceMode.InMemory);
        ExecutionTurnRecord unassociated = await this.Seed(store, null, mode: ExecutionPersistenceMode.Raw);
        ExecutionTurnRecord existing = await this.Seed(store, extant.Id);

        // Maintenance must not decode or load payloads, even when they are unusable review data.
        await using (ConversationDbContext db = JournalLedgerTests.OpenContext(path))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ExecutionTurns SET TranscriptSnapshotsJson = {"corrupt"} WHERE TurnId = {failedCreate.Identity.TurnId}");
        }

        Assert.AreEqual(new JournalPurgeResult(0, 0, 0), await store.Journal.PurgeOrphanedAsync(createdBefore: this.Time.GetUtcNow()));
        this.Time.Advance(TimeSpan.FromTicks(1));
        Assert.AreEqual(new JournalPurgeResult(1, 1, 1), await store.Journal.PurgeOrphanedAsync(createdBefore: this.Time.GetUtcNow()));
        Assert.IsNull(await store.Journal.GetReviewAsync(failedCreate.Identity.TurnId));
        Assert.AreEqual(new JournalPurgeResult(0, 0, 1), await store.Journal.PurgeOrphanedAsync());
        Assert.AreEqual(new JournalPurgeResult(1, 1, 0), await store.Journal.PurgeOrphanedAsync(allowActiveTurns: true));
        Assert.IsNull(await store.Journal.GetReviewAsync(active.Identity.TurnId));
        foreach (ExecutionTurnRecord kept in new[] { raw, inMemory, unassociated, existing })
        {
            Assert.IsNotNull(await store.Journal.GetReviewAsync(kept.Identity.TurnId));
        }

        Assert.AreEqual(new JournalPurgeResult(0, 0, 0), await store.Journal.PurgeOrphanedAsync(true));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OrphanSweep_RechecksExistenceAndStatusAfterAcquiringWriteLock(bool interruptInsteadOfCreate)
    {
        string path = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connected = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(path, this.Time, gate);
        using SqliteConversationStore sweep = await StoreTransactionTestSupport.CreateAsync(path, this.Time, connected);
        Conversation conversation = this.NewConversation();
        ExecutionTurnRecord turn = await this.Seed(first, conversation.Id, active: interruptInsteadOfCreate);
        JournalPurgeResult? result = null;
        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connected,
            () => interruptInsteadOfCreate
                ? ((IToolExecutionJournalStore)first).InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.Abandoned, this.Time.GetUtcNow()))
                : first.CreateAsync(conversation),
            async () => result = await sweep.Journal.PurgeOrphanedAsync());
        Assert.IsNull(errors.First);
        Assert.IsNull(errors.Second);
        Assert.AreEqual(interruptInsteadOfCreate ? new JournalPurgeResult(1, 1, 0) : new JournalPurgeResult(0, 0, 0), result);
        Assert.AreEqual(!interruptInsteadOfCreate, await sweep.Journal.GetReviewAsync(turn.Identity.TurnId) is not null);
        Assert.AreEqual(!interruptInsteadOfCreate, await sweep.GetConversationAsync(conversation.Id) is not null);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task OrphanSweep_RemovesCompletedDeletedConversationAndRetainsItsUsage()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IConversationStore>(store);
        services.AddConversations();
        services.AddToolExecutionJournaling();
        await using ServiceProvider app = services.BuildServiceProvider();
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
        FakeChatClient client = new FakeChatClient()
            .RespondWith(new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call", "echo")])))
            .RespondWith(Build.AssistantResponse("finished", new UsageDetails { InputTokenCount = 10 }));
        Guid id = await app.GetRequiredService<IConversationService>().CreateConversationAsync(client, Build.User("question"), options);
        ExecutionReviewRecord completed = (await store.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Completed))).Records.Single();
        Assert.AreEqual(ExecutionTurnStatus.Completed, completed.Status);
        await store.DeleteMultipleAsync([id]);
        Assert.IsNotNull(await store.Journal.GetReviewAsync(completed.TurnId));
        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path);
        Assert.AreEqual(new JournalPurgeResult(1, 1, 0), await store.Journal.PurgeOrphanedAsync());
        Assert.IsNull(await store.Journal.GetReviewAsync(completed.TurnId));
        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in before.Keys.Where(t => t is not "ExecutionTurns" and not "ToolExecutions"))
        {
            Assert.AreEqual(before[table], after[table]);
        }

        Assert.HasCount(2, await store.GetUsageAsync(new UsageQuery()));
        Assert.AreEqual(1, entries);
    }

    private TurnTranscriptSnapshot Snapshot(long sequence) => new(1, sequence, this.Time.GetUtcNow(), [Build.User("journalonly")], [], []);

    private ExecutionWrite Write(ExecutionTurnRecord turn) => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version,
        this.Snapshot(turn.Snapshots[^1].Sequence + 1), this.Time.GetUtcNow());

    private async Task<ExecutionTurnRecord> Seed(IToolExecutionJournalStore ledger, Guid? conversationId, bool active = false,
        ExecutionPersistenceMode mode = ExecutionPersistenceMode.ConversationStore)
    {
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(Guid.NewGuid(), conversationId, "live-owner"), mode,
            mode == ExecutionPersistenceMode.ConversationStore ? 0 : null, this.Snapshot(0), this.Time.GetUtcNow()));
        ToolInvocationCheckpoint checkpoint = new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 0, 0, 0), "call", "tool", null, this.Time.GetUtcNow());
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        if (!active)
        {
            turn = await ledger.InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.Abandoned, this.Time.GetUtcNow()));
        }

        return turn;
    }
}