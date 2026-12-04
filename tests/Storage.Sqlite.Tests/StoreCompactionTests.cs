using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class StoreCompactionTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task CompactAsync_ReclaimsFreePagesAndPreservesPersistedData()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Conversation retained = this.NewConversation(
            "retained title",
            [Build.User("retainedword"), Build.Assistant("reply")],
            isFavorite: true,
            path: "/retained/child");
        Conversation deleted = this.NewConversation(messages: [Build.User(new string('x', 256 * 1024))]);
        await store.CreateAsync(retained);
        await store.CreateAsync(deleted);
        await store.CreateFolderAsync("/empty/child");
        await store.RecordUsageAsync(new UsageRecord { ConversationId = deleted.Id, InputTokens = 7 });

        IToolExecutionJournalStore ledger = store;
        DateTimeOffset now = this.Time.GetUtcNow();
        
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(
            new BeginExecutionTurn(
                new JournaledTurnIdentity(Guid.NewGuid(), deleted.Id, "owner"),
                ExecutionPersistenceMode.ConversationStore,
                0,
                new TurnTranscriptSnapshot(1, 0, now, [Build.User("journalword")], [], []),
                now));
        
        await ledger.CheckpointInvocationAsync(
            new ExecutionWrite(
                turn.Identity.TurnId,
                turn.Identity.OwnerId,
                turn.Version,
                new TurnTranscriptSnapshot(1, 1, now, [Build.User("journalword")], [], []),
                now),
            new ToolInvocationCheckpoint(
                Guid.NewGuid(),
                turn.Identity,
                new ToolCallPosition(0, 0, 0, 0),
                "call",
                "tool",
                null,
                now));
        
        await store.DeleteAsync(deleted.Id, deleted.UpdatedAt);
        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path);

        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA freelist_count;";
        Assert.IsTrue((long)(await command.ExecuteScalarAsync())! > 0, "Deletion must leave unused pages to reclaim.");
        command.CommandText = "PRAGMA page_count;";
        long pagesBefore = (long)(await command.ExecuteScalarAsync())!;

        // Checkpoint only to measure physical file size; CompactAsync itself runs VACUUM alone.
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync();
        long sizeBefore = new FileInfo(path).Length;

        await store.CompactAsync();

        command.CommandText = "PRAGMA freelist_count;";
        Assert.AreEqual(0L, await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA page_count;";
        long pagesAfter = (long)(await command.ExecuteScalarAsync())!;
        Assert.IsTrue(pagesAfter < pagesBefore, "Compaction must reduce the database's page count.");

        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync();
        long sizeAfter = new FileInfo(path).Length;
        Assert.IsTrue(sizeAfter < sizeBefore, "The database file must shrink after checkpointing.");

        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], $"Compaction changed persisted data in {table}.");
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        Assert.AreEqual(retained.UpdatedAt, (await reopened.GetConversationAsync(retained.Id))!.UpdatedAt);
        Assert.AreEqual(retained.Id, (await reopened.SearchAsync("retainedword", new ConversationQuery())).Single().Id);
        Assert.IsNotNull(await reopened.Journal.GetReviewAsync(turn.Identity.TurnId));
        await reopened.AppendMessagesAsync(retained.Id, [Build.User("aftercompactword")], 2);
        Assert.AreEqual(retained.Id, (await reopened.SearchAsync("aftercompactword", new ConversationQuery())).Single().Id);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task CompactAsync_FirstOperationInitializesPooledStoreAndSupportsRepeatedCalls()
    {
        ServiceCollection services = new();
        services.AddSqliteConversations(this.NewDbPath());
        await using ServiceProvider provider = services.BuildServiceProvider();
        IConversationStore store = provider.GetRequiredService<IConversationStore>();

        await store.CompactAsync();
        await store.CompactAsync();

        await store.CreateFolderAsync("/after-compaction");
        CollectionAssert.AreEqual(new[] { "/after-compaction" }, (await store.GetFoldersAsync()).ToArray());
        Assert.HasCount(0, await store.GetConversationsAsync(new ConversationQuery()));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompactAsync_PreCanceledDoesNotInitializeOrChangeData(bool initialized)
    {
        string path = this.NewDbPath();
        ServiceCollection services = new();
        services.AddSqliteConversations(path);
        await using ServiceProvider provider = services.BuildServiceProvider();
        IConversationStore store = provider.GetRequiredService<IConversationStore>();
        if (initialized)
        {
            await store.CreateAsync(this.NewConversation(messages: [Build.User("retainedword")]));
        }

        Dictionary<string, string>? before = initialized ? await JournalTransactionTests.ReadRowsAsync(path) : null;
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() => store.CompactAsync(cancellation.Token));

        Assert.AreEqual(initialized, File.Exists(path));
        if (before is not null)
        {
            Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path);
            foreach (string table in before.Keys)
            {
                Assert.AreEqual(before[table], after[table]);
            }
        }

        await store.CompactAsync();
        Assert.HasCount(initialized ? 1 : 0, await store.GetConversationsAsync(new ConversationQuery()));
    }
}
