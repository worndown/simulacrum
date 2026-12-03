using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Tests;

[TestClass]
public sealed class JournalLedgerTests : SqliteStoreTestBase
{
    private DateTimeOffset Now => this.Time.GetUtcNow();

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("provider-id")]
    public async Task GoogleCallMetadata_SurvivesCheckpointOutcomeAndReopen(string? providerId)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        string internalId = Guid.NewGuid().ToString("N");
        Dictionary<string, object?> args = new() { ["value"] = "東京" };
        FunctionCallContent call = new(internalId, "lookup", args)
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { ["google.function_call_id"] = providerId }
        };
        ChatMessage assistant = new(ChatRole.Assistant, [call, new TextReasoningContent(null) { ProtectedData = "c2lnbmF0dXJl" }]);
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn, internalId, args);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn, Build.User("question"), assistant), checkpoint);
        turn = await ledger.RecordOutcomeAsync(this.Write(turn, Build.User("question"), assistant,
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent(internalId, "result")])),
            new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Now, this.Now, "result", true));
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(internalId, review.Attempts.Single().CallId);
        foreach (ExecutionSnapshot snapshot in review.Snapshots.Skip(1))
        {
            FunctionCallContent restored = snapshot.Messages[1].Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual(internalId, restored.CallId);
            Assert.AreEqual("lookup", restored.Name);
            Assert.IsNull(restored.RawRepresentation);
            Assert.IsTrue(restored.AdditionalProperties!.ContainsKey("google.function_call_id"));
            Assert.AreEqual(JsonSerializer.Serialize(providerId), JsonSerializer.Serialize(restored.AdditionalProperties["google.function_call_id"]));
            Assert.AreEqual("東京", JsonSerializer.SerializeToElement(restored.Arguments).GetProperty("value").GetString());
            Assert.AreEqual("c2lnbmF0dXJl", snapshot.Messages[1].Contents.OfType<TextReasoningContent>().Single().ProtectedData);
        }

        Assert.AreEqual(internalId, ((FunctionResultContent)review.Snapshots[^1].Messages[2].Contents.Single()).CallId);
    }

    [TestMethod]
    public async Task Reopen_PreservesCheckpointOutcomeInterruptionReviewAndDetachedEvidence()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        Assert.AreSame(store.Journal, store.Journal);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        using JsonDocument source = JsonDocument.Parse("{\"nested\":[1,\"日本語🙂\"]}");
        Dictionary<string, object?> args = new() { ["data"] = source.RootElement };
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn, args: args);
        ChatMessage call = new(ChatRole.Assistant, [new FunctionCallContent("reused", "lookup", args)]);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn, Build.User("question"), call), checkpoint);
        source.Dispose();
        args["data"] = "mutated";
        using (SqliteConversationStore reopenedCheckpoint = await this.CreateStoreAsync(path))
        {
            ExecutionReviewRecord unknown = (await reopenedCheckpoint.Journal.GetReviewAsync(turn.Identity.TurnId))!;
            Assert.AreEqual(ToolObservation.OutcomeUnknown, unknown.Attempts.Single().Observation);
            Assert.IsNull(unknown.Attempts.Single().InvocationStartedAt);
            Assert.AreEqual(checkpoint.AttemptId, unknown.Attempts.Single().AttemptId);
            Assert.AreEqual("日本語🙂", ((JsonElement)unknown.Attempts.Single().Arguments!["data"]!).GetProperty("nested")[1].GetString());
        }

        call = new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("reused", "lookup", new Dictionary<string, object?>())]);
        turn = await ledger.RecordOutcomeAsync(this.Write(turn, Build.User("question"), call,
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("reused", null)])),
            new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Now, this.Now, ResultCaptured: true));
        using (SqliteConversationStore reopenedOutcome = await this.CreateStoreAsync(path))
        {
            ToolExecutionReview returned = (await reopenedOutcome.Journal.GetReviewAsync(turn.Identity.TurnId))!.Attempts.Single();
            Assert.AreEqual(ToolObservation.Returned, returned.Observation);
            Assert.IsTrue(returned.ResultCaptured);
            Assert.IsNull(returned.Result);
        }

        turn = await ledger.InterruptTurnAsync(this.Write(turn, Build.User("question"), Build.Assistant("partial")),
            new TurnInterruption(TurnInterruptionReason.ModelFailure, this.Now, new ToolErrorDiagnostic("ModelError", "failed")), [new ToolErrorDiagnostic("Cleanup", "cleanup failed")]);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        await store.Journal.AcknowledgeReviewAsync(review, "reviewer", "checked externally");
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord persisted = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(3L, persisted.ExecutionVersion);
        CollectionAssert.AreEqual(new long[] { 0, 1, 2, 3 }, persisted.Snapshots.Select(s => s.Sequence).ToArray());
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, persisted.Status);
        Assert.AreEqual(TurnInterruptionReason.ModelFailure, persisted.InterruptionReason);
        Assert.AreEqual("cleanup failed", persisted.CleanupErrors.Single().Message);
        Assert.AreEqual("reviewer", persisted.ReviewerId);
        Assert.AreEqual("checked externally", persisted.ReviewNote);
        Assert.IsTrue(persisted.IsAcknowledgementCurrent);
        persisted.Snapshots[0].Messages[0].Contents.Clear();
        Assert.AreEqual("question", (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!.Snapshots[0].Messages[0].Text);
        await AssertForeignKeysAsync(path);
    }

    [TestMethod]
    public async Task ReusedCallIdsAndPositions_AllocateIndependentOrderedAttempts()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        for (int i = 0; i < 3; i++)
        {
            ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
            turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
            turn = await ledger.RecordOutcomeAsync(this.Write(turn), new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Now, this.Now, i, true));
        }

        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.HasCount(3, review.Attempts.Select(a => a.AttemptId).Distinct().ToArray());
        CollectionAssert.AreEqual(new long[] { 0, 1, 2 }, review.Attempts.Select(a => a.AttemptSequence).ToArray());
        Assert.IsTrue(review.Attempts.All(a => a.CallId == "reused"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NonDispatch_PreservesConfirmedCancellationOnSameCheckpoint(bool afterCheckpoint)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        ToolInvocationOutcome outcome = new(checkpoint.AttemptId, ToolObservation.NotInvoked,
            afterCheckpoint ? NotInvokedReason.CancelledBeforeDispatch : NotInvokedReason.MissingTool, null, this.Now);
        if (afterCheckpoint)
        {
            turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
            turn = await ledger.RecordOutcomeAsync(this.Write(turn), outcome);
            await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.SaveSnapshotAsync(this.Write(turn)));
        }
        else
        {
            turn = await ledger.RecordNotInvokedAsync(this.Write(turn), new FunctionCallContent("reused", "lookup"), checkpoint.Position, outcome);
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ToolExecutionReview attempt = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!.Attempts.Single();
        Assert.AreEqual(ToolObservation.NotInvoked, attempt.Observation);
        Assert.AreEqual(afterCheckpoint ? this.Now : (DateTimeOffset?)null, attempt.CheckpointedAt);
        Assert.IsNull(attempt.InvocationStartedAt);
    }

    [TestMethod]
    [DataRow(ExecutionPersistenceMode.Raw)]
    [DataRow(ExecutionPersistenceMode.InMemory)]
    public async Task CompletionAndSnapshotWrites_AreDurableAndTerminal(ExecutionPersistenceMode mode)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger, mode);
        turn = await ledger.SaveSnapshotAsync(this.Write(turn, Build.User("question")));
        turn = await ledger.CompleteTurnAsync(this.Write(turn, Build.User("question"), Build.Assistant("answer")), true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.Abandoned, this.Now)));
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(ExecutionTurnStatus.Completed, review.Status);
        Assert.AreEqual(this.Now, review.CompletedAt);
        Assert.HasCount(0, (await reopened.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records);
        Assert.HasCount(1, (await reopened.Journal.QueryReviewsAsync(new ExecutionReviewQuery(Status: ExecutionTurnStatus.Completed))).Records);
    }

    [TestMethod]
    public async Task IllegalTransitionsAndIdentityReuse_DoNotChangeEvidence()
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger, ExecutionPersistenceMode.ConversationStore, Guid.NewGuid());
        await Assert.ThrowsExactlyAsync<JournalConcurrencyConflictException>(() => this.Begin(ledger, turnId: turn.Identity.TurnId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.CompleteTurnAsync(this.Write(turn, Build.Assistant("final")), true));
        await Assert.ThrowsExactlyAsync<JournalConcurrencyConflictException>(() => ledger.SaveSnapshotAsync(this.Write(turn) with { OwnerId = "OWNER" }));
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.SaveSnapshotAsync(this.Write(turn)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.CheckpointInvocationAsync(this.Write(turn), this.Checkpoint(turn)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ledger.RecordOutcomeAsync(this.Write(turn),
            new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.OutcomeUnknown, null, null, this.Now)));
        ExecutionTurnRecord another = await this.Begin(ledger);
        ToolInvocationCheckpoint collision = this.Checkpoint(another) with { AttemptId = checkpoint.AttemptId };
        await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => ledger.CheckpointInvocationAsync(this.Write(another), collision));
        Assert.AreEqual(0L, (await store.Journal.GetReviewAsync(another.Identity.TurnId))!.ExecutionVersion);
        turn = await ledger.RecordOutcomeAsync(this.Write(turn), new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Threw, null, this.Now, this.Now, Error: new ToolErrorDiagnostic("Error", "failed")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.RecordOutcomeAsync(this.Write(turn),
            new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Now, this.Now, ResultCaptured: true)));
        Assert.AreEqual(2L, (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!.ExecutionVersion);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OutcomeCaptureLoss_CommitsMinimalMarkerAndAllowsOnlyInterruption(bool transcriptFailure)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        object result = transcriptFailure ? "safe result" : new Poison();
        ChatMessage message = new(ChatRole.Tool, [new FunctionResultContent("reused", new Poison())]);
        ToolInvocationOutcome observed = new(checkpoint.AttemptId, ToolObservation.Returned, null, this.Now, this.Now, result, true);
        ToolExecutionJournalException failure = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => ledger.RecordOutcomeAsync(
            transcriptFailure ? this.Write(turn, message) : this.Write(turn), observed));
        Assert.IsTrue(failure.EvidencePersisted);
        Assert.AreEqual(ToolObservation.Returned, failure.ObservedOutcome);
        Assert.IsTrue(failure.InvocationMayHaveStarted);
        Assert.AreEqual(2L, failure.DurableTurn!.Version);
        turn = failure.DurableTurn;
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.CheckpointInvocationAsync(this.Write(turn), this.Checkpoint(turn)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.SaveSnapshotAsync(this.Write(turn)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.CompleteTurnAsync(this.Write(turn, Build.Assistant("final")), true));
        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewRecord review = (await reopened.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(ToolObservation.Returned, review.Attempts.Single().Observation);
        Assert.IsFalse(review.Attempts.Single().ResultCaptured);
        Assert.IsNotNull(review.Attempts.Single().CaptureError);
        Assert.HasCount(0, review.Snapshots[^1].Messages);
        Assert.HasCount(1, review.Snapshots[^1].CaptureErrors);
        turn = await ledger.InterruptTurnAsync(this.Write(turn, message), new TurnInterruption(TurnInterruptionReason.JournalFailure, this.Now));
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, turn.Status);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CheckpointCaptureFailure_PersistsNeitherAttemptNorSnapshot(bool transcriptFailure)
    {
        using SqliteConversationStore store = await this.CreateStoreAsync();
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn, args: transcriptFailure ? null : new Dictionary<string, object?> { ["poison"] = new Poison() });
        ExecutionWrite write = transcriptFailure ? this.Write(turn, new ChatMessage(ChatRole.User, [new FunctionResultContent("id", new Poison())])) : this.Write(turn);
        ToolExecutionJournalException error = await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => ledger.CheckpointInvocationAsync(write, checkpoint));
        Assert.IsFalse(error.EvidencePersisted);
        Assert.IsFalse(error.InvocationMayHaveStarted);
        ExecutionReviewRecord review = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(0L, review.ExecutionVersion);
        Assert.HasCount(0, review.Attempts);
        Assert.HasCount(1, review.Snapshots);
    }

    [TestMethod]
    public async Task ReviewPagingAcknowledgementAndPurge_UseIndependentRevisionsAndBackendProvenance()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        List<ExecutionTurnRecord> turns = [];
        for (int i = 0; i < 5; i++)
        {
            turns.Add(await this.Begin(ledger, owner: i == 4 ? "OWNER" : "owner"));
        }

        ExecutionReviewQuery query = new(OwnerId: "owner", PageSize: 2);
        ExecutionReviewPage first = await store.Journal.QueryReviewsAsync(query);
        ExecutionReviewPage second = await store.Journal.QueryReviewsAsync(query with { ContinuationCursor = first.NextCursor });
        CollectionAssert.AreEqual(turns.Take(4).Select(t => t.Identity.TurnId).OrderBy(id => id.ToString("D"), StringComparer.Ordinal).ToArray(),
            first.Records.Concat(second.Records).Select(r => r.TurnId).ToArray());
        Assert.IsNull(second.NextCursor);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.Journal.QueryReviewsAsync(query with { ContinuationCursor = "invalid" }));
        foreach (ExecutionReviewQuery changed in new[]
                 {
                     query with { ConversationId = Guid.NewGuid() }, query with { OwnerId = "OWNER" },
                     query with { Status = ExecutionTurnStatus.Active }, query with { IncludeReviewed = true }
                 })
        {
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => store.Journal.QueryReviewsAsync(changed with { ContinuationCursor = first.NextCursor }));
        }

        ExecutionReviewPage resized = await store.Journal.QueryReviewsAsync(query with { PageSize = 1, ContinuationCursor = first.NextCursor });
        Assert.AreEqual(second.Records[0].TurnId, resized.Records.Single().TurnId);
        ExecutionTurnRecord turn = turns[0];
        ExecutionReviewRecord original = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        await store.Journal.AcknowledgeReviewAsync(original, "reviewer");
        ExecutionReviewRecord acknowledged = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.AreEqual(1L, acknowledged.ReviewVersion);
        Assert.AreEqual(original.ExecutionVersion, acknowledged.ExecutionVersion);
        Assert.AreEqual(original.UpdatedAt, acknowledged.UpdatedAt);
        await Assert.ThrowsExactlyAsync<JournalConcurrencyConflictException>(() => store.Journal.AcknowledgeReviewAsync(original, "reviewer"));
        await Assert.ThrowsExactlyAsync<JournalConcurrencyConflictException>(() => store.Journal.PurgeAsync(original, true));
        turn = await ledger.SaveSnapshotAsync(this.Write(turn));
        ExecutionReviewRecord staleAcknowledgement = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!;
        Assert.IsFalse(staleAcknowledgement.IsAcknowledgementCurrent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.Journal.PurgeAsync(staleAcknowledgement));
        using SqliteConversationStore other = await this.CreateStoreAsync(path);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => other.Journal.PurgeAsync(staleAcknowledgement, true));
        await store.Journal.PurgeAsync(staleAcknowledgement, true);
        Assert.IsNull(await store.Journal.GetReviewAsync(turn.Identity.TurnId));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => store.Journal.PurgeAsync(staleAcknowledgement, true));
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => ledger.SaveSnapshotAsync(this.Write(turn)));
    }

    [TestMethod]
    public async Task OldActiveOtherOwner_DiscoveryAndReopenLeaveEvidenceUnchanged()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore owner = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = owner;
        ExecutionTurnRecord turn = await this.Begin(ledger, owner: "another-live-owner");
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        Dictionary<string, string> before = await JournalTransactionTests.ReadRowsAsync(path);
        this.Time.Advance(TimeSpan.FromDays(365));
        using SqliteConversationStore reader = await this.CreateStoreAsync(path);
        for (int i = 0; i < 2; i++)
        {
            ExecutionReviewRecord review = (await reader.Journal.QueryReviewsAsync(new ExecutionReviewQuery())).Records.Single();
            Assert.AreEqual(ExecutionTurnStatus.Active, review.Status);
            Assert.AreEqual("another-live-owner", review.OwnerId);
            Assert.AreEqual(turn.Version, review.ExecutionVersion);
            Assert.AreEqual(turn.UpdatedAt, review.UpdatedAt);
            Assert.AreEqual(ToolObservation.OutcomeUnknown, review.Attempts.Single().Observation);
            Assert.AreEqual("A tool may already have run; check its outcome before requesting another execution.", review.Attempts.Single().Advisory);
            Assert.IsNull(review.InterruptionReason);
        }

        Dictionary<string, string> after = await JournalTransactionTests.ReadRowsAsync(path);
        foreach (string table in before.Keys)
        {
            Assert.AreEqual(before[table], after[table]);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CorruptOrUnsupportedPayloads_PreserveScalarEvidenceInWholeReviewPage(bool unsupported)
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        turn = await ledger.RecordOutcomeAsync(this.Write(turn), new ToolInvocationOutcome(checkpoint.AttemptId, ToolObservation.Returned, null, this.Now, this.Now, "value", true));
        turn = await ledger.InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.Abandoned, this.Now));
        ExecutionTurnRecord healthy = await this.Begin(ledger);
        await using ConversationDbContext db = OpenContext(path);
        if (unsupported)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ExecutionTurns SET TranscriptPayloadVersion = 99 WHERE TurnId = {turn.Identity.TurnId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ToolExecutions SET PayloadVersion = 99 WHERE AttemptId = {checkpoint.AttemptId}");
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ExecutionTurns SET TranscriptSnapshotsJson = {"{"}, InterruptionJson = {"{"} WHERE TurnId = {turn.Identity.TurnId}");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ToolExecutions SET ArgumentsJson = {"{"}, ResultJson = {"{"} WHERE AttemptId = {checkpoint.AttemptId}");
        }

        using SqliteConversationStore reopened = await this.CreateStoreAsync(path);
        ExecutionReviewPage page = await reopened.Journal.QueryReviewsAsync(new ExecutionReviewQuery());
        Assert.HasCount(2, page.Records);
        ExecutionReviewRecord damaged = page.Records.Single(r => r.TurnId == turn.Identity.TurnId);
        Assert.AreEqual(3L, damaged.ExecutionVersion);
        Assert.AreEqual(ExecutionTurnStatus.Interrupted, damaged.Status);
        Assert.AreEqual(ToolObservation.Returned, damaged.Attempts.Single().Observation);
        Assert.AreEqual(checkpoint.AttemptId, damaged.Attempts.Single().AttemptId);
        Assert.IsNotNull(damaged.Attempts.Single().CaptureError);
        Assert.IsTrue(damaged.Snapshots[^1].CaptureErrors.Count > 0);
        Assert.HasCount(0, page.Records.Single(r => r.TurnId == healthy.Identity.TurnId).Snapshots[0].CaptureErrors);
        await reopened.Journal.PurgeAsync(damaged);
    }

    [TestMethod]
    public async Task CorruptUnresolvedArguments_KeepUnknownObservationWithReadDiagnostic()
    {
        string path = this.NewDbPath();
        using SqliteConversationStore store = await this.CreateStoreAsync(path);
        IToolExecutionJournalStore ledger = store;
        ExecutionTurnRecord turn = await this.Begin(ledger);
        ToolInvocationCheckpoint checkpoint = this.Checkpoint(turn);
        turn = await ledger.CheckpointInvocationAsync(this.Write(turn), checkpoint);
        await using ConversationDbContext db = OpenContext(path);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ToolExecutions SET ArgumentsJson = {"{"} WHERE AttemptId = {checkpoint.AttemptId}");
        ToolExecutionReview attempt = (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!.Attempts.Single();
        Assert.AreEqual(ToolObservation.OutcomeUnknown, attempt.Observation);
        Assert.IsNull(attempt.ObservedAt);
        Assert.IsNotNull(attempt.CaptureError);
        Assert.AreEqual("ReadArguments", attempt.CaptureError.Stage);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ExecutionTurns SET TranscriptSnapshotsJson = {"{"} WHERE TurnId = {turn.Identity.TurnId}");
        await Assert.ThrowsExactlyAsync<ToolExecutionJournalException>(() => ledger.InterruptTurnAsync(this.Write(turn), new TurnInterruption(TurnInterruptionReason.JournalFailure, this.Now)));
        Assert.AreEqual("{", (await db.ExecutionTurns.SingleAsync()).TranscriptSnapshotsJson);
        Assert.AreEqual(turn.Version, (await store.Journal.GetReviewAsync(turn.Identity.TurnId))!.ExecutionVersion);
    }

    [TestMethod]
    public void Codec_RoundTripsAIContentPartialUpdatesAndSafeReplayWithoutTouchingRuntimeGraphs()
    {
        using JsonDocument replay = JsonDocument.Parse("{\"provider\":\"metadata\"}");
        ChatMessage message = new(ChatRole.Assistant, [
            new TextContent("Unicode 日本語🙂") { RawRepresentation = new Poison() },
            new TextReasoningContent("reason") { RawRepresentation = replay.RootElement },
            new FunctionCallContent("id", "tool", new Dictionary<string, object?> { ["nested"] = new[] { 1, 2 } }),
            new FunctionResultContent("id", new { structuredContent = new { ok = true }, content = new[] { new { type = "text", text = "MCP" } } }) { Exception = new InvalidOperationException("live") },
            new DataContent(new byte[] { 1, 2, 3 }, "image/png")
        ])
        {
            MessageId = "message-id", AuthorName = "author", RawRepresentation = "safe replay",
            AdditionalProperties = new AdditionalPropertiesDictionary { ["llama.raw_response"] = "provider framing" }
        };
        ChatResponseUpdate update = new()
        {
            MessageId = "message-id", Role = ChatRole.Assistant,
            Contents = [new TextContent("partial")], RawRepresentation = new Poison(), AdditionalProperties = new AdditionalPropertiesDictionary { ["safe"] = replay.RootElement }
        };
        TurnTranscriptSnapshot snapshot = this.Snapshot(0, message) with { PartialUpdates = [update], ActiveModelRequestIndex = 2 };
        JournalCapture<TurnTranscriptSnapshot> capture = JournalCodec.CaptureTranscript(snapshot);
        Assert.IsTrue(capture.Captured, string.Join(", ", capture.Errors.Select(e => e.Message)));
        replay.Dispose();
        message.Contents.Clear();
        TurnTranscriptSnapshot decoded = JournalCodec.DeserializeSnapshots(JournalCodec.SerializeSnapshots([capture.Value!], 1), 1).Single();
        Assert.AreEqual("message-id", decoded.Messages.Single().MessageId);
        Assert.AreEqual("author", decoded.Messages.Single().AuthorName);
        Assert.HasCount(5, decoded.Messages.Single().Contents);
        Assert.AreEqual("provider framing", ((JsonElement)decoded.Messages.Single().AdditionalProperties!["llama.raw_response"]!).GetString());
        Assert.AreEqual("safe replay", ((JsonElement)decoded.Messages.Single().AdditionalProperties![JournalCodec.ReplayProperty]!).GetString());
        Assert.IsNull(decoded.Messages.Single().RawRepresentation);
        Assert.IsTrue(decoded.Messages.Single().Contents.All(c => c.RawRepresentation is null));
        Assert.IsNull(decoded.Messages.Single().Contents.OfType<FunctionResultContent>().Single().Exception);
        Assert.AreEqual("partial", decoded.PartialUpdates.Single().Text);
        Assert.AreEqual(2, decoded.ActiveModelRequestIndex);
        Assert.IsFalse(decoded.StreamCompleted);
    }

    [TestMethod]
    public void Diagnostics_AreBoundedWithoutFormattingObjectsOrExceptions()
    {
        ToolErrorDiagnostic diagnostic = JournalCodec.CaptureException(new InvalidOperationException(new string('x', 9000)));
        Assert.IsTrue(diagnostic.Message.EndsWith(" [truncated]", StringComparison.Ordinal));
        Assert.AreEqual(JournalCodec.DiagnosticLimit + " [truncated]".Length, diagnostic.Message.Length);
        Assert.IsFalse(JournalCodec.CaptureResult(new Poison()).Captured);
        Assert.IsFalse(JournalCodec.CaptureResult(new InvalidOperationException("live")).Captured);
    }

    internal static ConversationDbContext OpenContext(string path) => new(new DbContextOptionsBuilder<ConversationDbContext>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString()).Options);

    private TurnTranscriptSnapshot Snapshot(long sequence, params ChatMessage[] messages)
        => new(1, sequence, this.Now, messages, [], []);

    private ExecutionWrite Write(ExecutionTurnRecord turn, params ChatMessage[] messages)
        => new(turn.Identity.TurnId, turn.Identity.OwnerId, turn.Version, this.Snapshot(turn.Snapshots[^1].Sequence + 1, messages), this.Now);

    private Task<ExecutionTurnRecord> Begin(IToolExecutionJournalStore ledger, ExecutionPersistenceMode mode = ExecutionPersistenceMode.Raw,
        Guid? conversationId = null, string owner = "owner", Guid? turnId = null)
        => ledger.BeginTurnAsync(new BeginExecutionTurn(new JournaledTurnIdentity(turnId ?? Guid.NewGuid(), conversationId, owner), mode,
            mode == ExecutionPersistenceMode.ConversationStore ? 0 : null, this.Snapshot(0, Build.User("question")), this.Now));

    private ToolInvocationCheckpoint Checkpoint(ExecutionTurnRecord turn, string callId = "reused", IReadOnlyDictionary<string, object?>? args = null)
        => new(Guid.NewGuid(), turn.Identity, new ToolCallPosition(0, 1, 0, 0), callId, "lookup", args, this.Now);

    private sealed class Poison
    {
        public string Value => throw new InvalidOperationException("Cannot capture this value.");
        public override string ToString() => throw new InvalidOperationException("Formatting must never run.");
    }
}