using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalTransactionTests : SqliteStoreTestBase
{
    [TestMethod]
    [DataRow("begin", false)]
    [DataRow("snapshot", false)]
    [DataRow("checkpoint", false)]
    [DataRow("not-invoked", false)]
    [DataRow("outcome", false)]
    [DataRow("interrupt", false)]
    [DataRow("complete", false)]
    [DataRow("acknowledge", false)]
    [DataRow("purge", false)]
    [DataRow("orphans", false)]
    [DataRow("begin", true)]
    [DataRow("snapshot", true)]
    [DataRow("checkpoint", true)]
    [DataRow("not-invoked", true)]
    [DataRow("outcome", true)]
    [DataRow("interrupt", true)]
    [DataRow("complete", true)]
    [DataRow("acknowledge", true)]
    [DataRow("purge", true)]
    [DataRow("orphans", true)]
    public async Task FailureAfterActualWritesBeforeCommit_RollsBackAllEvidence(string operation, bool cancel)
    {
        string path = this.NewDbPath();
        using CancellationTokenSource cancellation = new();
        AfterWriteFailure failure = new(cancel ? cancellation : null);
        DeleteFailure deletion = new(failure);
        using SqliteConversationStore store = await StoreTransactionTestSupport.CreateAsync(path, this.Time, failure, deletion);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await ledger.BeginTurnAsync(this.BeginRequest());
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        if (operation is "outcome" or "purge" or "orphans")
        {
            turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        }

        if (operation == "orphans")
        {
            turn = await ledger.BeginTurnAsync(this.BeginRequest(ExecutionPersistenceMode.ConversationStore, Guid.NewGuid()));
            checkpoint = this.Checkpoint(turn);
            turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
            turn = await ledger.InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.Abandoned, this.Time.GetUtcNow()));
        }

        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Dictionary<string, string> before = await ReadRowsAsync(path);
        failure.Armed = true;
        CancellationToken token = cancellation.Token;

        Task Act() => operation switch
        {
            "begin" => ledger.BeginTurnAsync(this.BeginRequest(), token),
            "snapshot" => ledger.SaveSnapshotAsync(this.Write(turn), token),
            "checkpoint" => ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint, token),
            "not-invoked" => ledger.RecordNotInvokedAsync(this.Write(turn), new FunctionCallContent("call", "tool"), new ToolCallPosition(0, 0, 0, 0),
                new ToolInvocationOutcome(Guid.NewGuid(), ToolObservation.NotInvoked, NotInvokedReason.MissingTool, null, this.Time.GetUtcNow()), token),
            "outcome" => ledger.RecordOutcomeAsync(this.Write(turn),
                new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Time.GetUtcNow(), this.Time.GetUtcNow(), "observed", true), token),
            "interrupt" => ledger.InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.Abandoned, this.Time.GetUtcNow()), cancellationToken: token),
            "complete" => ledger.CompleteTurnAsync(this.Write(turn), true, token),
            "acknowledge" => store.Journal.AcknowledgeReviewAsync(review, "reviewer", cancellationToken: token),
            "purge" => store.Journal.PurgeAsync(review, true, token),
            "orphans" => store.Journal.PurgeOrphanedAsync(cancellationToken: token),
            _ => throw new InvalidOperationException()
        };

        Exception error = cancel ? await Assert.ThrowsAsync<OperationCanceledException>(Act) : await Assert.ThrowsAsync<Exception>(Act);
        Assert.IsTrue(failure.Fired, "Fault/cancellation must follow a real write inside the transaction.");
        if (!cancel && operation == "outcome")
        {
            Assert.IsInstanceOfType<ToolExecutionJournalException>(error);
            ToolExecutionJournalException journalError = (ToolExecutionJournalException)error;
            Assert.AreEqual(ToolObservation.Returned, journalError.ObservedOutcome);
            Assert.IsFalse(journalError.EvidencePersisted);
        }

        Dictionary<string, string> after = await ReadRowsAsync(path);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table], $"Failed {operation} changed {table}.");
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        Assert.AreEqual(review.ExecutionVersion, (await reopened.Journal.GetReviewAsync(review.TurnId))!.ExecutionVersion);
        if (operation == "outcome")
        {
            Assert.AreEqual(ToolObservation.OutcomeUnknown, (await reopened.Journal.GetReviewAsync(review.TurnId))!.Attempts.Single().Observation);
        }

        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    [DataRow("checkpoint")]
    [DataRow("outcome")]
    [DataRow("snapshot")]
    [DataRow("acknowledge")]
    [DataRow("purge")]
    public async Task OverlappingWriters_AllowExactlyOneRevisionMutation(string operation)
    {
        string path = this.NewDbPath();
        WriteGate gate = new();
        ConnectionSignal connected = new();
        using SqliteConversationStore first = await StoreTransactionTestSupport.CreateAsync(path, this.Time, gate);
        using SqliteConversationStore second = await StoreTransactionTestSupport.CreateAsync(path, this.Time, connected);
        IToolExecutionJournalStore left = first, right = second;
        ExecutionTurnRecord turn = await left.BeginTurnAsync(this.BeginRequest());
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        if (operation is "outcome" or "purge")
        {
            turn = await left.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        }

        ExecutionWrite write = this.Write(turn);
        ExecutionReviewRecord firstReview = (await first.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        ExecutionReviewRecord secondReview = (await second.Journal.GetReviewAsync(turn.Identity.TurnId))!;

        Task Act(IToolExecutionJournalStore ledger, ToolExecutionJournal journal, ExecutionReviewRecord review) => operation switch
        {
            "checkpoint" => ledger.CheckpointInvocationAsync(write, this.Checkpoint(turn)),
            "outcome" => ledger.RecordOutcomeAsync(write, new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Time.GetUtcNow(), this.Time.GetUtcNow(), "result", true)),
            "snapshot" => ledger.SaveSnapshotAsync(write),
            "acknowledge" => journal.AcknowledgeReviewAsync(review, "reviewer"),
            "purge" => journal.PurgeAsync(review, true),
            _ => throw new InvalidOperationException()
        };

        (Exception? First, Exception? Second) errors = await StoreTransactionTestSupport.RunOverlappingAsync(gate, connected,
            () => Act(left, first.Journal, firstReview), () => Act(right, second.Journal, secondReview));
        Assert.IsNull(errors.First);
        if (operation == "purge")
        {
            Assert.IsInstanceOfType<KeyNotFoundException>(errors.Second);
        }
        else
        {
            Assert.IsInstanceOfType<JournalConcurrencyConflictException>(errors.Second);
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord? persisted = await reopened.Journal.GetReviewAsync(turn.Identity.TurnId);
        if (operation == "purge")
        {
            Assert.IsNull(persisted);
        }
        else
        {
            Assert.IsNotNull(persisted);
            Assert.AreEqual(operation == "acknowledge" ? turn.Version : turn.Version + 1, persisted.ExecutionVersion);
            Assert.AreEqual(operation == "acknowledge" ? 1L : 0L, persisted.ReviewVersion);
            Assert.AreEqual(operation == "acknowledge" ? turn.Snapshots.Count : turn.Snapshots.Count + 1, persisted.Snapshots.Count);
        }

        await AssertForeignKeysAsync(path);
    }

    internal static async Task<Dictionary<string, string>> ReadRowsAsync(string path, bool includeJournal = true)
    {
        await using SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString());
        await connection.OpenAsync();
        Dictionary<string, string> rows = [];
        string[] tables = ["Folders", "Conversations", "Messages", "ContentParts", "UsageRecords", "ConversationFts"];
        foreach (string table in includeJournal ? tables.Concat(["ExecutionTurns", "ToolExecutions"]) : tables)
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} ORDER BY rowid";
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            List<object[]> values = [];
            while (await reader.ReadAsync())
            {
                object[] row = new object[reader.FieldCount];
                reader.GetValues(row);
                values.Add(row);
            }

            rows[table] = JsonSerializer.Serialize(values);
        }

        return rows;
    }

    private TurnTranscriptSnapshot Snapshot(long sequence) => new(1, sequence, this.Time.GetUtcNow(), [Build.Assistant("final")], [], []);

    private ExecutionWrite Write(ExecutionTurnRecord turn) => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version,
        this.Snapshot(turn.Snapshots[^1].Sequence + 1), this.Time.GetUtcNow());

    private BeginExecutionTurn BeginRequest(ExecutionPersistenceMode mode = ExecutionPersistenceMode.Raw, Guid? conversationId = null)
        => new(new JournaledTurnIdentity(Guid.NewGuid(), conversationId, "owner"), mode, mode == ExecutionPersistenceMode.ConversationStore ? 0 : null,
            this.Snapshot(0), this.Time.GetUtcNow());

    private ToolInvocationCheckpoint Checkpoint(ExecutionTurnRecord turn) => new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 0, 0, 0),
        "call", "tool", null, this.Time.GetUtcNow());

    private sealed class AfterWriteFailure(CancellationTokenSource? cancellation) : SaveChangesInterceptor
    {
        public bool Armed { get; set; }
        public bool Fired { get; private set; }

        public void Fail()
        {
            if (!this.Armed)
            {
                return;
            }

            this.Armed = false;
            this.Fired = true;
            if (cancellation is not null)
            {
                cancellation.Cancel();
            }
            else
            {
                throw new Microsoft.EntityFrameworkCore.DbUpdateException("Injected failure after writes, before commit.");
            }
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (this.Armed)
            {
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(eventData.Context!.Database.CurrentTransaction);
                this.Fail();
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class DeleteFailure(AfterWriteFailure failure) : DbCommandInterceptor
    {
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (failure.Armed && command.CommandText.StartsWith("DELETE FROM \"ExecutionTurns\"", StringComparison.Ordinal))
            {
                Assert.IsTrue(result > 0);
                Assert.IsNotNull(command.Transaction);
                failure.Fail();
            }

            return ValueTask.FromResult(result);
        }
    }
}