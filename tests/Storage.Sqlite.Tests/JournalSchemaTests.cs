using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Chat.Querying;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Mapping;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalSchemaTests : SqliteStoreTestBase
{
    [TestMethod]
    public async Task UpgradeFromInitialMigration_PreservesEveryHistoryFolderContentUsageAndSearchRow()
    {
        string path = this.NewDbPath();
        Guid conversationId = Guid.NewGuid();
        await using (ConversationDbContext initial = JournalLedgerTests.OpenContext(path))
        {
            await initial.GetService<IMigrator>().MigrateAsync("20261116221642_InitialCreate");
            Assert.HasCount(1, (await initial.Database.GetAppliedMigrationsAsync()).ToArray());
            initial.Folders.Add(new FolderEntity { Path = "/日本語", ParentPath = "/" });
            initial.Folders.Add(new FolderEntity { Path = "/日本語/empty", ParentPath = "/日本語" });
            ConversationEntity conversation = new()
            {
                Id = conversationId, Name = "searchable title", Path = "/日本語", IsFavorite = true,
                CreatedAt = this.Time.GetUtcNow(), UpdatedAt = this.Time.GetUtcNow().AddTicks(123)
            };
            conversation.Messages.Add(MessageMapper.ToEntity(new ChatMessage(ChatRole.User, [
                new TextContent("searchable text 日本語🙂"),
                new DataContent(new byte[] { 1, 2, 3 }, "image/png")
            ])
            {
                MessageId = Guid.NewGuid().ToString(),
                AuthorName = "author", AdditionalProperties = new AdditionalPropertiesDictionary { ["property"] = new { nested = true } }
            }, conversationId, 0, this.Time.GetUtcNow()));
            conversation.Messages.Add(MessageMapper.ToEntity(new ChatMessage(ChatRole.Assistant, [
                new FunctionCallContent("id", "lookup", new Dictionary<string, object?> { ["arg"] = 12 }),
                new FunctionResultContent("id", new { answer = 42 })
            ]), conversationId, 1, this.Time.GetUtcNow()));
            initial.Conversations.Add(conversation);
            initial.UsageRecords.Add(new UsageRecordEntity
            {
                Id = Guid.NewGuid(), ConversationId = conversationId, TurnId = Guid.NewGuid(), Provider = "Azure", Publisher = "openai",
                ModelId = "deployment", ModelName = "model", Timestamp = this.Time.GetUtcNow(), InputTokens = 12,
                OutputTokens = 4, CachedInputTokens = 2, ReasoningTokens = 3
            });
            await initial.SaveChangesAsync();
        }

        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path, false);
        using SqliteConversationStore upgraded = await this.CreateStoreAsync(path);
        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path, false);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], $"Upgrade changed {table}.");
        }

        Assert.HasCount(1, await upgraded.SearchAsync("searchable", new ConversationQuery()));
        Assert.HasCount(1, await upgraded.SearchRawAsync("searchable AND text", new ConversationQuery()));
        Assert.HasCount(2, (await upgraded.GetConversationAsync(conversationId))!.Messages);
        await using ConversationDbContext db = JournalLedgerTests.OpenContext(path);
        Assert.HasCount(2, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        Assert.IsFalse(db.Database.HasPendingModelChanges());
        Assert.AreEqual(1, await db.Folders.CountAsync(f => f.Path == "/"));
        Assert.AreEqual(0, await db.ExecutionTurns.CountAsync());
        Assert.AreEqual(0, await db.ToolExecutions.CountAsync());
        Assert.HasCount(0, await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'trigger' AND (sql LIKE '%ExecutionTurns%' OR sql LIKE '%ToolExecutions%')").ToListAsync());
        Assert.IsFalse(db.Model.FindEntityType(typeof(ExecutionTurnEntity))!.GetForeignKeys().Any());
        IForeignKey fk = db.Model.FindEntityType(typeof(ToolExecutionEntity))!.GetForeignKeys().Single();
        Assert.AreEqual(typeof(ExecutionTurnEntity), fk.PrincipalEntityType.ClrType);
        Assert.AreEqual(DeleteBehavior.Cascade, fk.DeleteBehavior);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task AllJournalTimestamps_IncludingNullableFields_NormalizeUtcWithoutLosingTicks()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        DateTimeOffset stamp = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.FromHours(10)).AddTicks(1234567);
        TurnTranscriptSnapshot Snapshot(long sequence) => new(1, sequence, stamp, [Build.Assistant("final")], [], []);
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(Guid.NewGuid(), null, "owner"), ExecutionPersistenceMode.Raw, null, Snapshot(0), stamp));
        ExecutionWrite Write() => new(turn.Identity.TurnId, "owner", turn.Version, Snapshot(turn.Snapshots[^1].Sequence + 1), stamp);
        ToolInvocationCheckpoint checkpoint = new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 0, 0, 0), "call", "tool", null, stamp);
        turn = await ledger.CheckpointInvocationAsync(Write(), checkpoint);
        turn = await ledger.RecordOutcomeAsync(Write(), new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, stamp, stamp, ResultCaptured: true));
        turn = await ledger.CompleteTurnAsync(Write(), true);
        this.Time.SetUtcNow(stamp);
        await store.Journal.AcknowledgeReviewAsync((await store.Journal.GetReviewAsync(turn.Identity.TurnId))!, "reviewer");
        await using ConversationDbContext db = JournalLedgerTests.OpenContext(path);
        string utc = stamp.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffK", CultureInfo.InvariantCulture);
        foreach (string column in new[] { "CreatedAt", "UpdatedAt", "CompletedAt", "ReviewedAt" })
        {
            string sql = $"SELECT {column} AS Value FROM ExecutionTurns";
            Assert.AreEqual(utc, (await db.Database.SqlQueryRaw<string>(sql).ToListAsync()).Single());
        }

        foreach (string column in new[] { "CheckpointedAt", "InvocationStartedAt", "ObservedAt" })
        {
            string sql = $"SELECT {column} AS Value FROM ToolExecutions";
            Assert.AreEqual(utc, (await db.Database.SqlQueryRaw<string>(sql).ToListAsync()).Single());
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(stamp.UtcTicks, review.CompletedAt!.Value.UtcTicks);
        Assert.AreEqual(TimeSpan.Zero, review.CompletedAt.Value.Offset);
        Assert.AreEqual(stamp.UtcTicks, review.Attempts.Single().ObservedAt!.Value.UtcTicks);
    }

    [TestMethod]
    [DataRow("ExecutionTurns", "Version = -1")]
    [DataRow("ExecutionTurns", "ReviewVersion = -1")]
    [DataRow("ExecutionTurns", "LatestSnapshotSequence = -1")]
    [DataRow("ExecutionTurns", "TranscriptPayloadVersion = 0")]
    [DataRow("ExecutionTurns", "PersistenceMode = 9")]
    [DataRow("ExecutionTurns", "PersistenceMode = 2")]
    [DataRow("ExecutionTurns", "BaseMessageCount = -1")]
    [DataRow("ExecutionTurns", "Status = 9")]
    [DataRow("ExecutionTurns", "Status = 2")]
    [DataRow("ExecutionTurns", "CompletedAt = '2026-01-01'")]
    [DataRow("ExecutionTurns", "InterruptionReason = 99")]
    [DataRow("ToolExecutions", "AttemptSequence = -1")]
    [DataRow("ToolExecutions", "ModelRequestIndex = -1")]
    [DataRow("ToolExecutions", "MessageIndex = -1")]
    [DataRow("ToolExecutions", "ContentIndex = -1")]
    [DataRow("ToolExecutions", "CallOccurrenceIndex = -1")]
    [DataRow("ToolExecutions", "PayloadVersion = 0")]
    [DataRow("ToolExecutions", "Observation = 4, ObservedAt = '2026-01-01'")]
    [DataRow("ToolExecutions", "Observation = NULL, ObservedAt = '2026-01-01'")]
    [DataRow("ToolExecutions", "InvocationStartedAt = '2026-01-01'")]
    [DataRow("ToolExecutions", "CheckpointedAt = NULL")]
    [DataRow("ToolExecutions", "DispatchState = 2")]
    [DataRow("ToolExecutions", "DispatchState = 1, Observation = 0, ObservedAt = '2026-01-01'")]
    [DataRow("ToolExecutions", "DispatchState = 1, Observation = 0, ObservedAt = '2026-01-01', NotInvokedReason = 0")]
    [DataRow("ToolExecutions", "Observation = 1, ObservedAt = '2026-01-01', InvocationStartedAt = '2026-01-01'")]
    [DataRow("ToolExecutions", "Observation = 2, ObservedAt = '2026-01-01', InvocationStartedAt = '2026-01-01'")]
    public async Task SchemaChecks_RejectInvalidScalarEvidenceIncludingNullableCheckLoopholes(string table, string assignment)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        DateTimeOffset now = this.Time.GetUtcNow();
        TurnTranscriptSnapshot snapshot = new(1, 0, now, [], [], []);
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(Guid.NewGuid(), null, "owner"), ExecutionPersistenceMode.Raw, null, snapshot, now));
        await ledger.CheckpointInvocationAsync(new ExecutionWrite(turn.Identity.TurnId, "owner", 0, snapshot with { Sequence = 1 }, now),
            new ToolInvocationCheckpoint(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 0, 0, 0), "call", "tool", null, now));
        await using ConversationDbContext db = JournalLedgerTests.OpenContext(path);

        // Identifiers/assignments are fixed test cases; they cannot be SQL parameters.
        string invalidSql = $"UPDATE {table} SET {assignment}";
        await Assert.ThrowsExactlyAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(invalidSql));
        Assert.AreEqual(1L, (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!.ExecutionVersion);
    }
}