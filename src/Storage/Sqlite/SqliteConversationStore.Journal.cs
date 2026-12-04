using System.Data.Common;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Execution;
using Simulacrum.AI.Execution;
using Simulacrum.AI.Storage.Sqlite.Entities;
using Simulacrum.AI.Storage.Sqlite.Mapping;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// Persists execution journal evidence and supports review, acknowledgement, and explicit maintenance.
/// </summary>
public sealed partial class SqliteConversationStore
{
    /// <summary>
    /// Purges conversation-store journal rows whose conversations are absent, honoring age and active-turn filters.
    /// </summary>
    async Task<JournalPurgeResult> IJournalOrphanMaintenanceStore.PurgeOrphanedAsync(OrphanedJournalPurgeRequest request, CancellationToken cancellationToken)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        IQueryable<ExecutionTurnEntity> candidates = db.ExecutionTurns.Where(t => t.PersistenceMode == ExecutionPersistenceMode.ConversationStore &&
                                                                                  t.ConversationId != null && !db.Conversations.Any(c => c.Id == t.ConversationId));
        if (request.CreatedBefore is { } cutoff)
        {
            candidates = candidates.Where(t => t.CreatedAt < cutoff);
        }

        long skipped = request.AllowActiveTurns ? 0 : await candidates.LongCountAsync(t => t.Status == ExecutionTurnStatus.Active, cancellationToken).ConfigureAwait(false);
        if (!request.AllowActiveTurns)
        {
            candidates = candidates.Where(t => t.Status != ExecutionTurnStatus.Active);
        }

        long turns = await candidates.LongCountAsync(cancellationToken).ConfigureAwait(false);
        long attempts = await db.ToolExecutions.LongCountAsync(a => candidates.Any(t => t.TurnId == a.TurnId), cancellationToken).ConfigureAwait(false);
        await candidates.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new JournalPurgeResult(turns, attempts, skipped);
    }

    /// <summary>
    /// Atomically begins a journaled turn with its initial transcript snapshot and a unique turn identifier.
    /// </summary>
    async Task<ExecutionTurnRecord> IToolExecutionJournalStore.BeginTurnAsync(BeginExecutionTurn request, CancellationToken cancellationToken)
    {
        ExecutionJournalInvariants.ValidateBegin(request);
        JournalCapture<TurnTranscriptSnapshot> capture = JournalCodec.CaptureTranscript(request.InitialSnapshot);
        if (!capture.Captured)
        {
            throw CaptureFailure(request.Identity, null, "BeginTurn", capture.Errors[0]);
        }

        try
        {
            await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
            if (await db.ExecutionTurns.AnyAsync(t => t.TurnId == request.Identity.TurnId, cancellationToken).ConfigureAwait(false))
            {
                throw new JournalConcurrencyConflictException(request.Identity.TurnId, "Turn ID cannot be reused.");
            }

            ExecutionTurnEntity entity = new()
            {
                TurnId = request.Identity.TurnId, ConversationId = request.Identity.ConversationId, OwnerId = request.Identity.OwnerId,
                PersistenceMode = request.PersistenceMode, Status = ExecutionTurnStatus.Active, BaseMessageCount = request.BaseMessageCount,
                CreatedAt = request.CreatedAt.ToUniversalTime(),
                UpdatedAt = (request.CreatedAt > request.InitialSnapshot.CapturedAt ? request.CreatedAt : request.InitialSnapshot.CapturedAt).ToUniversalTime(),
                TranscriptSnapshotsJson = JournalCodec.SerializeSnapshots([capture.Value!], JournalCodec.PayloadVersion)
            };
            db.ExecutionTurns.Add(entity);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return JournalMapper.ToRecord(entity);
        }
        catch (Exception error) when (error is DbException or DbUpdateException)
        {
            throw new ToolExecutionJournalException(request.Identity, null, "BeginTurn", "Write", error, false);
        }
    }

    /// <summary>
    /// Appends a validated transcript snapshot and advances the turn's execution version.
    /// </summary>
    Task<ExecutionTurnRecord> IToolExecutionJournalStore.SaveSnapshotAsync(ExecutionWrite write, CancellationToken cancellationToken)
        => this.MutateJournalAsync(write, "SaveSnapshot", null, null,
            (turn, attempts) => ExecutionJournalInvariants.ValidateSnapshotWrite(turn, write, attempts), _ => null, false, cancellationToken);

    /// <summary>
    /// Durably records tool arguments and a pre-invocation checkpoint together with the turn snapshot.
    /// </summary>
    Task<ExecutionTurnRecord> IToolExecutionJournalStore.CheckpointInvocationAsync(
        ExecutionWrite write, ToolInvocationCheckpoint checkpoint, CancellationToken cancellationToken)
        => this.MutateJournalAsync(write, "CheckpointInvocation", checkpoint.AttemptId, null,
            (turn, attempts) => ExecutionJournalInvariants.ValidateCheckpoint(turn, write, checkpoint, attempts), entity =>
            {
                JournalCapture<JsonElement> arguments = JournalCodec.CaptureArguments(checkpoint.Arguments);
                if (!arguments.Captured)
                {
                    throw CaptureFailure(checkpoint.Identity, checkpoint.AttemptId, "CheckpointInvocation", arguments.Errors[0]);
                }

                ToolExecutionEntity attempt = NewAttempt(entity, checkpoint.AttemptId, checkpoint.Position, checkpoint.CallId, checkpoint.ToolName);
                attempt.CheckpointedAt = checkpoint.CheckpointedAt.ToUniversalTime();
                attempt.ArgumentsJson = JournalCodec.SerializeValue(arguments.Value);
                entity.Attempts.Add(attempt);
                return null;
            }, false, cancellationToken);

    /// <summary>
    /// Records a tool call that was not invoked, including its arguments, reason, and transcript snapshot.
    /// </summary>
    Task<ExecutionTurnRecord> IToolExecutionJournalStore.RecordNotInvokedAsync(ExecutionWrite write,
        FunctionCallContent call, ToolCallPosition position, ToolInvocationOutcome outcome, CancellationToken cancellationToken)
        => this.MutateJournalAsync(write, "RecordNotInvoked", outcome.AttemptId, outcome,
            (turn, attempts) => ExecutionJournalInvariants.ValidateNotInvoked(turn, write, call, position, outcome, attempts), entity =>
            {
                JournalCapture<JsonElement> arguments = JournalCodec.CaptureArguments(call.Arguments is null ? null : new Dictionary<string, object?>(call.Arguments));
                if (!arguments.Captured)
                {
                    throw CaptureFailure(new JournaledTurnIdentity(entity.TurnId, entity.ConversationId, entity.OwnerId), outcome.AttemptId, "RecordNotInvoked", arguments.Errors[0]);
                }

                ToolExecutionEntity attempt = NewAttempt(entity, outcome.AttemptId, position, call.CallId, call.Name);
                attempt.ArgumentsJson = JournalCodec.SerializeValue(arguments.Value);
                EvidenceCaptureError? error = ApplyOutcome(attempt, outcome);
                entity.Attempts.Add(attempt);
                return error;
            }, false, cancellationToken);

    /// <summary>
    /// Records an invocation outcome and transcript snapshot, preserving diagnostics if evidence capture fails.
    /// </summary>
    Task<ExecutionTurnRecord> IToolExecutionJournalStore.RecordOutcomeAsync(
        ExecutionWrite write, ToolInvocationOutcome outcome, CancellationToken cancellationToken)
        => this.MutateJournalAsync(write, "RecordOutcome", outcome.AttemptId, outcome,
            (turn, attempts) => ExecutionJournalInvariants.ValidateOutcomeWrite(turn, write, outcome, attempts),
            entity => ApplyOutcome(entity.Attempts.Single(a => a.AttemptId == outcome.AttemptId), outcome), true, cancellationToken);

    /// <summary>
    /// Marks a turn interrupted and persists its final evidence, interruption details, and cleanup errors.
    /// </summary>
    Task<ExecutionTurnRecord> IToolExecutionJournalStore.InterruptTurnAsync(ExecutionWrite write, TurnInterruption interruption,
        IReadOnlyList<ToolErrorDiagnostic>? cleanupErrors, CancellationToken cancellationToken)
        => this.MutateJournalAsync(write, "InterruptTurn", null, null,
            (turn, _) => ExecutionJournalInvariants.ValidateInterruption(turn, write, interruption), entity =>
            {
                TurnInterruption safe = interruption with
                {
                    Error = interruption.Error is null ? null : JournalCodec.Bound(interruption.Error),
                    CaptureError = interruption.CaptureError is null ? null : JournalCodec.Bound(interruption.CaptureError)
                };
                entity.Status = ExecutionTurnStatus.Interrupted;
                entity.InterruptionReason = interruption.Reason;
                entity.InterruptionJson = JournalCodec.Serialize(new InterruptionEnvelope(JournalCodec.PayloadVersion, safe,
                    (cleanupErrors ?? []).Select(JournalCodec.Bound).ToArray()));
                return null;
            }, true, cancellationToken);

    /// <summary>
    /// Completes a standalone journaled turn after validating its exchange and invocation evidence.
    /// </summary>
    Task<ExecutionTurnRecord> IToolExecutionJournalStore.CompleteTurnAsync(
        ExecutionWrite write, bool exchangeComplete, CancellationToken cancellationToken)
        => this.MutateJournalAsync(write, "CompleteTurn", null, null,
            (turn, attempts) => ExecutionJournalInvariants.ValidateStandaloneCompletion(turn, write, exchangeComplete, attempts), entity =>
            {
                entity.Status = ExecutionTurnStatus.Completed;
                entity.CompletedAt = write.UpdatedAt.ToUniversalTime();
                return null;
            }, false, cancellationToken);

    /// <summary>
    /// Loads a turn and its invocation evidence for review, or returns <c>null</c> if the turn is absent.
    /// </summary>
    async Task<ExecutionReviewRecord?> IToolExecutionJournalStore.GetReviewAsync(Guid turnId, CancellationToken cancellationToken)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        ExecutionTurnEntity? entity = await db.ExecutionTurns.AsNoTracking().Include(t => t.Attempts)
            .SingleOrDefaultAsync(t => t.TurnId == turnId, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : JournalMapper.ToReview(entity);
    }

    /// <summary>
    /// Queries a page of journal reviews using validated filters and a continuation cursor.
    /// </summary>
    async Task<ExecutionReviewPage> IToolExecutionJournalStore.QueryReviewsAsync(ExecutionReviewQuery query, CancellationToken cancellationToken)
    {
        query.Validate();
        ReviewCursor? cursor = query.ContinuationCursor is { } encoded ? DecodeReviewCursor(encoded, query) : null;
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        IQueryable<ExecutionTurnEntity> rows = db.ExecutionTurns.AsNoTracking();
        if (query.ConversationId is { } conversationId)
        {
            rows = rows.Where(t => t.ConversationId == conversationId);
        }

        if (query.OwnerId is { } ownerId)
        {
            rows = rows.Where(t => t.OwnerId == ownerId);
        }

        rows = query.Status is { } status ? rows.Where(t => t.Status == status) : rows.Where(t => t.Status != ExecutionTurnStatus.Completed);
        if (!query.IncludeReviewed)
        {
            rows = rows.Where(t => t.ReviewedExecutionVersion == null || t.ReviewedExecutionVersion != t.Version);
        }

        if (cursor is not null)
        {
            // SQLite GUIDs use uppercase canonical D format. Compare/order in SQL, never page an in-memory scan.
            string id = cursor.TurnId.ToString("D").ToUpperInvariant();
            rows = rows.Where(t => t.UpdatedAt > cursor.UpdatedAt || (t.UpdatedAt == cursor.UpdatedAt && t.TurnId.ToString().CompareTo(id) > 0));
        }

        List<ExecutionTurnEntity> page = await rows.OrderBy(t => t.UpdatedAt).ThenBy(t => t.TurnId)
            .Take(query.PageSize + 1).Include(t => t.Attempts).ToListAsync(cancellationToken).ConfigureAwait(false);
        bool more = page.Count > query.PageSize;
        if (more)
        {
            page.RemoveAt(page.Count - 1);
        }

        string? next = more
            ? Convert.ToBase64String(Encoding.UTF8.GetBytes(JournalCodec.Serialize(
                new ReviewCursor(2, page[^1].UpdatedAt, page[^1].TurnId, query.ConversationId, query.OwnerId, query.Status, query.IncludeReviewed))))
            : null;
        return new ExecutionReviewPage(page.Select(JournalMapper.ToReview).ToArray(), next);
    }

    /// <summary>
    /// Records a review acknowledgement when both execution and review concurrency versions match.
    /// </summary>
    async Task IToolExecutionJournalStore.AcknowledgeReviewAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion,
        string reviewerId, string? note, CancellationToken cancellationToken)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        ExecutionTurnEntity entity = await LoadJournalAsync(db, turnId, cancellationToken).ConfigureAwait(false);
        ExecutionJournalInvariants.ValidateAcknowledgement(JournalMapper.ToRecord(entity), turnId, expectedExecutionVersion, expectedReviewVersion, reviewerId);
        entity.ReviewVersion = checked(entity.ReviewVersion + 1);
        entity.ReviewedExecutionVersion = entity.Version;
        entity.ReviewerId = reviewerId;
        entity.ReviewNote = note;
        entity.ReviewedAt = this.timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a turn and its attempts after validating concurrency versions and permission to purge active evidence.
    /// </summary>
    async Task IToolExecutionJournalStore.PurgeAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion,
        bool allowActiveTurn, CancellationToken cancellationToken)
    {
        await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
        await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
        ExecutionTurnEntity entity = await LoadJournalAsync(db, turnId, cancellationToken).ConfigureAwait(false);
        ExecutionJournalInvariants.ValidatePurge(JournalMapper.ToRecord(entity), turnId, expectedExecutionVersion, expectedReviewVersion, allowActiveTurn);
        await db.ExecutionTurns.Where(t => t.TurnId == turnId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a journal exception describing capture failure and any observed or durably written evidence.
    /// </summary>
    private static ToolExecutionJournalException CaptureFailure(JournaledTurnIdentity identity, Guid? attemptId,
        string operation, EvidenceCaptureError error, ToolInvocationOutcome? observation = null, ExecutionTurnRecord? durable = null)
        => new(identity, attemptId, operation, "Capture", new InvalidOperationException(error.Message),
            observation?.InvocationStartedAt is not null, observation: observation, durableTurn: durable);

    /// <summary>
    /// Creates an invocation attempt row with its call position and the next sequence number for the turn.
    /// </summary>
    private static ToolExecutionEntity NewAttempt(ExecutionTurnEntity entity, Guid id, ToolCallPosition position, string? callId, string toolName)
        => new()
        {
            AttemptId = id, TurnId = entity.TurnId, AttemptSequence = entity.Attempts.Count == 0 ? 0 : checked(entity.Attempts.Max(a => a.AttemptSequence) + 1),
            ModelRequestIndex = position.ModelRequestIndex, MessageIndex = position.MessageIndex,
            ContentIndex = position.ContentIndex, CallOccurrenceIndex = position.CallOccurrenceIndex, CallId = callId, ToolName = toolName
        };

    /// <summary>
    /// Copies an observed outcome into an attempt row, captures its result, and returns any capture error.
    /// </summary>
    private static EvidenceCaptureError? ApplyOutcome(ToolExecutionEntity attempt, ToolInvocationOutcome outcome)
    {
        EvidenceCaptureError? error = outcome.CaptureError is null ? null : JournalCodec.Bound(outcome.CaptureError);
        attempt.Observation = outcome.Observation;
        attempt.NotInvokedReason = outcome.NotInvokedReason;
        attempt.DispatchState = outcome.Observation == ToolObservation.NotInvoked ? ToolDispatchState.NotInvoked : ToolDispatchState.Checkpointed;
        attempt.InvocationStartedAt = outcome.InvocationStartedAt?.ToUniversalTime();
        attempt.ObservedAt = outcome.ObservedAt.ToUniversalTime();
        attempt.ErrorJson = outcome.Error is null ? null : JournalCodec.Serialize(JournalCodec.Bound(outcome.Error));
        attempt.ResultCaptured = outcome.ResultCaptured;
        if (outcome.ResultCaptured && error is null)
        {
            JournalCapture<JsonElement> result = JournalCodec.CaptureResult(outcome.Result);
            if (result.Captured)
            {
                attempt.ResultJson = JournalCodec.SerializeValue(result.Value);
            }
            else
            {
                error = result.Errors[0];
            }
        }

        if (error is not null)
        {
            attempt.ResultCaptured = false;
            attempt.ResultJson = null;
            attempt.CaptureErrorJson = JournalCodec.Serialize(error);
        }

        return error;
    }

    /// <summary>
    /// Loads a tracked execution turn and its attempts, throwing <see cref="KeyNotFoundException"/> if absent.
    /// </summary>
    private static async Task<ExecutionTurnEntity> LoadJournalAsync(ConversationDbContext db, Guid turnId, CancellationToken cancellationToken)
        => await db.ExecutionTurns.Include(t => t.Attempts).SingleOrDefaultAsync(t => t.TurnId == turnId, cancellationToken).ConfigureAwait(false)
           ?? throw new KeyNotFoundException("Execution turn not found.");

    /// <summary>
    /// Decodes a review cursor, verifies that it matches the query, and normalizes its timestamp to UTC.
    /// </summary>
    private static ReviewCursor DecodeReviewCursor(string encoded, ExecutionReviewQuery query)
    {
        try
        {
            ReviewCursor cursor = JournalCodec.Deserialize<ReviewCursor>(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
            if (cursor.Version != 2 || cursor.TurnId == Guid.Empty || cursor.ConversationId != query.ConversationId ||
                !string.Equals(cursor.OwnerId, query.OwnerId, StringComparison.Ordinal) || cursor.Status != query.Status ||
                cursor.IncludeReviewed != query.IncludeReviewed)
            {
                throw new FormatException();
            }

            return cursor with { UpdatedAt = cursor.UpdatedAt.ToUniversalTime() };
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            throw new ArgumentException("Invalid journal review cursor.", nameof(encoded), error);
        }
    }

    /// <summary>
    /// Validates and atomically applies a journal mutation and snapshot, advancing the execution version.
    /// </summary>
    private async Task<ExecutionTurnRecord> MutateJournalAsync(ExecutionWrite write, string operation, Guid? attemptId,
        ToolInvocationOutcome? observation, Action<ExecutionTurnRecord, IReadOnlyList<ToolExecutionRecord>> validate,
        Func<ExecutionTurnEntity, EvidenceCaptureError?> mutate, bool allowDiagnosticSnapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        JournaledTurnIdentity? identity = null;
        try
        {
            await using ConversationDbContext db = await this.CreateContextAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteTransaction tx = await BeginWriteTransactionAsync(db, cancellationToken).ConfigureAwait(false);
            ExecutionTurnEntity entity = await LoadJournalAsync(db, write.TurnId, cancellationToken).ConfigureAwait(false);
            ExecutionTurnRecord turn = JournalMapper.ToRecord(entity);
            identity = turn.Identity;

            // A review fallback is not an encoding upgrade or permission to replace original bytes.
            if (turn.Snapshots.Any(s => s.CaptureErrors.Any(e => e.Stage == "ReadTranscript")))
            {
                throw new ToolExecutionJournalException(identity, attemptId, operation, "Read",
                    new InvalidOperationException("Stored transcript evidence cannot be decoded."),
                    observation?.InvocationStartedAt is not null, observation: observation);
            }

            ToolExecutionRecord[] attempts = entity.Attempts.OrderBy(a => a.AttemptSequence).Select(a => JournalMapper.ToRecord(a, identity)).ToArray();
            validate(turn, attempts);

            JournalCapture<TurnTranscriptSnapshot> capture = JournalCodec.CaptureTranscript(write.Snapshot);
            if (!capture.Captured && !allowDiagnosticSnapshot)
            {
                throw CaptureFailure(identity, attemptId, operation, capture.Errors[0]);
            }

            EvidenceCaptureError? captureError = mutate(entity) ?? capture.Errors.FirstOrDefault();
            TurnTranscriptSnapshot snapshot = captureError is null ? capture.Value! : JournalCodec.DiagnosticSnapshot(write.Snapshot, [captureError]);

            // A transcript capture loss on an outcome must be reflected on the scalar observation too.
            if (captureError is not null && attemptId is { } id && observation is not null)
            {
                ToolExecutionEntity attempt = entity.Attempts.Single(a => a.AttemptId == id);
                attempt.ResultCaptured = false;
                attempt.ResultJson = null;
                attempt.CaptureErrorJson = JournalCodec.Serialize(JournalCodec.Bound(captureError));
            }

            entity.TranscriptSnapshotsJson = JournalCodec.SerializeSnapshots(turn.Snapshots.Append(snapshot).ToArray(), JournalCodec.PayloadVersion);
            entity.LatestSnapshotSequence = snapshot.Sequence;
            entity.TranscriptPayloadVersion = JournalCodec.PayloadVersion;
            entity.UpdatedAt = write.UpdatedAt.ToUniversalTime();
            entity.Version = checked(entity.Version + 1);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            ExecutionTurnRecord durable = JournalMapper.ToRecord(entity);
            if (captureError is not null && operation != "InterruptTurn")
            {
                throw CaptureFailure(identity, attemptId, operation, captureError, observation, durable);
            }

            return durable;
        }
        catch (Exception error) when (error is DbException or DbUpdateException)
        {
            identity ??= new JournaledTurnIdentity(write.TurnId, null, write.OwnerId);
            throw new ToolExecutionJournalException(identity, attemptId, operation, "Write", error,
                observation?.InvocationStartedAt is not null, observation: observation);
        }
    }

    /// <summary>
    /// Versioned continuation position bound to the filters of a journal review query.
    /// </summary>
    /// <param name="Version">Cursor encoding version.</param>
    /// <param name="UpdatedAt">Execution update timestamp of the last returned turn.</param>
    /// <param name="TurnId">Identifier of the last returned turn, used to break timestamp ties.</param>
    /// <param name="ConversationId">Conversation filter bound to the cursor.</param>
    /// <param name="OwnerId">Owner filter bound to the cursor.</param>
    /// <param name="Status">Execution status filter bound to the cursor.</param>
    /// <param name="IncludeReviewed">Whether acknowledged execution versions are included.</param>
    private sealed record ReviewCursor(
        int Version,
        DateTimeOffset UpdatedAt,
        Guid TurnId,
        Guid? ConversationId,
        string? OwnerId,
        ExecutionTurnStatus? Status,
        bool IncludeReviewed);
}