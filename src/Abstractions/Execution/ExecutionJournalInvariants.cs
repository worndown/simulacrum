using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

/// <summary>
/// Persistence-independent validation, with no mutation, dispatch, or recovery. Backends apply
/// these checks against authoritative evidence inside the same transaction as their writes.
/// Global attempt uniqueness and same-database history completion remain backend obligations.
/// </summary>
internal static class ExecutionJournalInvariants
{
    /// <summary>
    /// Validates a new turn's identity, persistence mode, baseline history count, and initial snapshot.
    /// </summary>
    public static void ValidateBegin(BeginExecutionTurn request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Identity);
        if (!Enum.IsDefined(request.PersistenceMode))
        {
            throw new ArgumentOutOfRangeException(nameof(request.PersistenceMode));
        }

        if (request.BaseMessageCount is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.BaseMessageCount));
        }

        if (request.PersistenceMode == ExecutionPersistenceMode.ConversationStore &&
            (request.Identity.ConversationId is null || request.BaseMessageCount is null))
        {
            throw new ArgumentException("Conversation-store turns require a conversation ID and base message count.");
        }

        ValidateSnapshot(request.InitialSnapshot);
        if (request.InitialSnapshot.Sequence != 0)
        {
            throw new ArgumentException("Initial snapshot sequence must be zero.");
        }
    }

    /// <summary>
    /// Validates an active snapshot update and rejects unresolved attempts, capture failures, or observed cancellation.
    /// </summary>
    public static void ValidateSnapshotWrite(
        ExecutionTurnRecord turn, ExecutionWrite write, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        ValidateActiveMutation(turn, write);
        ValidateCanProceed(turn, attempts);
        Require(attempts.All(a => a.Outcome is not null), turn, "An unresolved attempt permits only an outcome or interruption.");
    }

    /// <summary>
    /// Validates a new invocation checkpoint against the turn identity, current evidence, and timestamp bounds.
    /// </summary>
    public static void ValidateCheckpoint(ExecutionTurnRecord turn, ExecutionWrite write,
        ToolInvocationCheckpoint checkpoint, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        ValidateSnapshotWrite(turn, write, attempts);
        ValidateDispatchSnapshot(turn, write.Snapshot);
        ValidateNewAttempt(turn, attempts, checkpoint.AttemptId);
        Require(checkpoint.Identity == turn.Identity, turn, "Checkpoint identity does not match the turn.");
        ArgumentNullException.ThrowIfNull(checkpoint.Position);
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpoint.ToolName);
        Require(checkpoint.CheckpointedAt >= turn.CreatedAt && checkpoint.CheckpointedAt <= write.UpdatedAt, turn,
            "Invalid checkpoint timestamp.");
    }

    /// <summary>
    /// Validates a new non-dispatched attempt with a reason, no invocation start time, and a consistent result capture.
    /// </summary>
    public static void ValidateNotInvoked(ExecutionTurnRecord turn, ExecutionWrite write,
        FunctionCallContent call, ToolCallPosition position, ToolInvocationOutcome outcome, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        ValidateSnapshotWrite(turn, write, attempts);
        ValidateDispatchSnapshot(turn, write.Snapshot);
        ValidateNewAttempt(turn, attempts, outcome.AttemptId);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(position);
        ArgumentException.ThrowIfNullOrWhiteSpace(call.Name);
        Require(outcome.Observation == ToolObservation.NotInvoked && outcome.InvocationStartedAt is null &&
                outcome.NotInvokedReason is { } reason && Enum.IsDefined(reason), turn, "Non-dispatch requires a reason and no start time.");
        Require(outcome.ObservedAt >= turn.CreatedAt && outcome.ObservedAt <= write.UpdatedAt, turn, "Invalid observation timestamp.");
        Require(outcome.ResultCaptured || outcome.Result is null, turn, "Uncaptured results must not contain a value.");
    }

    /// <summary>
    /// Validates the first terminal observation for an unresolved checkpointed attempt.
    /// </summary>
    public static void ValidateOutcomeWrite(ExecutionTurnRecord turn, ExecutionWrite write,
        ToolInvocationOutcome outcome, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        ValidateActiveMutation(turn, write);
        ValidateCanProceed(turn, attempts);
        ToolExecutionRecord attempt = attempts.SingleOrDefault(a => a.AttemptId == outcome.AttemptId)
                                      ?? throw new KeyNotFoundException("Tool attempt not found.");
        Require(attempt.Identity == turn.Identity, turn, "Attempt belongs to a different turn.");
        Require(attempt.Outcome is null && attempt.DispatchState == ToolDispatchState.Checkpointed &&
                attempt.CheckpointedAt is not null, turn, "An attempt's terminal observation cannot be overwritten.");
        ValidateOutcome(turn, attempt, outcome, write.UpdatedAt);
    }

    /// <summary>
    /// Validates an active turn's interruption reason and observation time.
    /// </summary>
    public static void ValidateInterruption(ExecutionTurnRecord turn, ExecutionWrite write, TurnInterruption interruption)
    {
        ValidateActiveMutation(turn, write);
        if (!Enum.IsDefined(interruption.Reason))
        {
            throw new ArgumentOutOfRangeException(nameof(interruption.Reason));
        }

        Require(interruption.ObservedAt >= turn.CreatedAt && interruption.ObservedAt <= write.UpdatedAt, turn, "Invalid interruption timestamp.");
    }

    /// <summary>
    /// Validates successful completion for a raw or in-memory turn with complete evidence and resolved tool calls.
    /// </summary>
    public static void ValidateStandaloneCompletion(ExecutionTurnRecord turn, ExecutionWrite write,
        bool exchangeComplete, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        ValidateActiveMutation(turn, write);
        ValidateCanProceed(turn, attempts);
        Require(turn.PersistenceMode != ExecutionPersistenceMode.ConversationStore, turn,
            "Conversation-store completion requires an atomic history commit.");
        ValidateExchangeComplete(turn, write.Snapshot, exchangeComplete, attempts);
    }

    /// <summary>
    /// Used by the conversation adapter inside its atomic history/journal transaction.
    /// </summary>
    public static void ValidateAtomicCompletion(
        ExecutionTurnRecord turn, JournaledTurnIdentity identity, long expectedVersion,
        TurnTranscriptSnapshot finalSnapshot, DateTimeOffset updatedAt, bool exchangeComplete,
        IReadOnlyList<ToolExecutionRecord> attempts)
    {
        ValidateActiveMutation(turn, new ExecutionWrite(identity.TurnId, identity.OwnerId, expectedVersion, finalSnapshot, updatedAt));
        Require(identity.ConversationId == turn.Identity.ConversationId, turn, "Commit conversation identity does not match the turn.");
        Require(turn.PersistenceMode == ExecutionPersistenceMode.ConversationStore, turn,
            "Atomic history completion requires conversation-store mode.");
        ValidateExchangeComplete(turn, finalSnapshot, exchangeComplete, attempts);
    }

    /// <summary>
    /// Validates the reviewer identifier and the expected execution and review revisions.
    /// </summary>
    public static void ValidateAcknowledgement(ExecutionTurnRecord turn, Guid turnId,
        long expectedExecutionVersion, long expectedReviewVersion, string reviewerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reviewerId);
        ValidateReviewVersions(turn, turnId, expectedExecutionVersion, expectedReviewVersion);
    }

    /// <summary>
    /// Validates the expected execution and review revisions and requires opt-in to purge an active turn.
    /// </summary>
    public static void ValidatePurge(ExecutionTurnRecord turn, Guid turnId,
        long expectedExecutionVersion, long expectedReviewVersion, bool allowActiveTurn)
    {
        ValidateReviewVersions(turn, turnId, expectedExecutionVersion, expectedReviewVersion);
        Require(turn.Status != ExecutionTurnStatus.Active || allowActiveTurn, turn,
            "Purging active evidence requires explicit opt-in.");
    }

    internal static void ValidateExchangeComplete(
        ExecutionTurnRecord turn, TurnTranscriptSnapshot snapshot, bool exchangeComplete, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        Require(exchangeComplete && attempts.All(a => a.Outcome is not null), turn,
            "Completion requires a successful final generation and no unresolved attempts.");
        Require(attempts.All(a => a.Outcome?.Observation != ToolObservation.Cancelled &&
                                  a.Outcome?.NotInvokedReason != NotInvokedReason.CancelledBeforeDispatch), turn,
            "Observed cancellation prevents completion.");
        ValidateDispatchSnapshot(turn, snapshot);
        Require(snapshot.CaptureErrors.Count == 0 && turn.Snapshots.All(s => s.CaptureErrors.Count == 0) &&
                attempts.All(a => a.Outcome?.CaptureError is null), turn,
            "Capture failure prevents completion.");

        // Each occurrence needs a result. Additional results require explicit, durable repeat
        // submissions at that same occurrence; a reused provider ID alone grants no credit.
        List<string?> repeatResults = attempts.Where(a => a.Outcome?.ResultCaptured == true)
            .GroupBy(a => (a.Position, a.CallId))
            .SelectMany(g => g.Skip(1).Select(a => a.CallId)).ToList();
        List<string?> precedingCalls = [];
        List<FunctionCallContent> outstanding = [];
        foreach (AIContent content in snapshot.Messages.SelectMany(m => m.Contents))
        {
            if (content is FunctionCallContent call)
            {
                outstanding.Add(call);
                precedingCalls.Add(call.CallId);
            }

            if (content is FunctionResultContent result)
            {
                int index = outstanding.FindIndex(c => string.Equals(c.CallId, result.CallId, StringComparison.Ordinal));
                if (index >= 0)
                {
                    outstanding.RemoveAt(index);
                }
                else
                {
                    int repeat = repeatResults.FindIndex(id => string.Equals(id, result.CallId, StringComparison.Ordinal));
                    Require(repeat >= 0 && precedingCalls.Contains(result.CallId), turn,
                        "A tool result has no preceding call occurrence or durable repeat submission.");
                    repeatResults.RemoveAt(repeat);
                }
            }
        }

        Require(outstanding.Count == 0, turn, "Every call occurrence requires a correlated result.");
        Require(snapshot.Messages.Count > 0 && snapshot.Messages[^1].Role == ChatRole.Assistant &&
                !snapshot.Messages[^1].Contents.OfType<FunctionCallContent>().Any(), turn,
            "The exchange must end with a successful final assistant response.");
    }

    private static void ValidateActiveMutation(ExecutionTurnRecord turn, ExecutionWrite request)
    {
        if (request.TurnId == Guid.Empty)
        {
            throw new ArgumentException("Turn ID must not be empty.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.OwnerId);
        ArgumentOutOfRangeException.ThrowIfNegative(request.ExpectedVersion);
        if (request.TurnId != turn.Identity.TurnId)
        {
            throw new KeyNotFoundException("Execution turn not found.");
        }

        if (request.ExpectedVersion != turn.Version || !string.Equals(request.OwnerId, turn.Identity.OwnerId, StringComparison.Ordinal))
        {
            throw new JournalConcurrencyConflictException(request.TurnId, "Execution version or owner does not match.");
        }

        Require(turn.Status == ExecutionTurnStatus.Active && turn.Interruption is null, turn, "Terminal turns cannot resume or change execution evidence.");
        ValidateSnapshot(request.Snapshot);
        Require(turn.Snapshots.Count > 0 && request.Snapshot.Sequence == checked(turn.Snapshots[^1].Sequence + 1), turn,
            "Snapshot sequence must advance exactly once.");
        Require(request.UpdatedAt >= turn.UpdatedAt && request.Snapshot.CapturedAt >= turn.Snapshots[^1].CapturedAt &&
                request.Snapshot.CapturedAt <= request.UpdatedAt, turn, "Execution timestamps must not regress.");
    }

    private static void ValidateCanProceed(ExecutionTurnRecord turn, IReadOnlyList<ToolExecutionRecord> attempts)
    {
        Require(attempts.All(a => a.Outcome?.CaptureError is null) && turn.Snapshots.All(s => s.CaptureErrors.Count == 0), turn,
            "Capture failure permits only interruption.");
        Require(attempts.All(a => a.Outcome?.Observation != ToolObservation.Cancelled &&
                                  a.Outcome?.NotInvokedReason != NotInvokedReason.CancelledBeforeDispatch), turn,
            "Observed cancellation permits only interruption.");
    }

    private static void ValidateSnapshot(TurnTranscriptSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(snapshot.Messages);
        ArgumentNullException.ThrowIfNull(snapshot.PartialUpdates);
        ArgumentNullException.ThrowIfNull(snapshot.CaptureErrors);
        if (snapshot.PayloadVersion != TurnTranscriptSnapshot.CurrentPayloadVersion)
        {
            throw new ArgumentException("Unsupported snapshot write version.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(snapshot.Sequence);
        if (snapshot.ActiveModelRequestIndex is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(snapshot.ActiveModelRequestIndex));
        }
    }

    private static void ValidateNewAttempt(ExecutionTurnRecord turn, IReadOnlyList<ToolExecutionRecord> attempts, Guid attemptId)
    {
        if (attemptId == Guid.Empty)
        {
            throw new ArgumentException("Attempt ID must not be empty.");
        }

        Require(attempts.All(a => a.AttemptId != attemptId), turn, "Attempt IDs cannot be reused.");
    }

    private static void ValidateDispatchSnapshot(ExecutionTurnRecord turn, TurnTranscriptSnapshot snapshot)
        => Require(snapshot.ActiveModelRequestIndex is null &&
                   (snapshot.PartialUpdates.Count == 0 || snapshot.StreamCompleted) && snapshot.CaptureErrors.Count == 0, turn,
            "Calls from open or unsuccessful model requests cannot be submitted.");

    private static void ValidateOutcome(ExecutionTurnRecord turn, ToolExecutionRecord attempt, ToolInvocationOutcome outcome, DateTimeOffset updatedAt)
    {
        if (!Enum.IsDefined(outcome.Observation) || outcome.Observation == ToolObservation.OutcomeUnknown)
        {
            throw new ArgumentOutOfRangeException(nameof(outcome.Observation), "Unknown is a review classification, not a terminal observation.");
        }

        Require(outcome.ObservedAt >= attempt.CheckpointedAt && outcome.ObservedAt <= updatedAt, turn, "Invalid observation timestamp.");
        Require(outcome.ResultCaptured || outcome.Result is null, turn, "Uncaptured results must not contain a value.");
        if (outcome.Observation == ToolObservation.NotInvoked)
        {
            Require(outcome.NotInvokedReason == NotInvokedReason.CancelledBeforeDispatch && outcome.InvocationStartedAt is null, turn,
                "Only confirmed cancellation before entry can terminate a checkpoint as not invoked.");
        }
        else
        {
            Require(outcome.NotInvokedReason is null && outcome.InvocationStartedAt is not null &&
                    outcome.InvocationStartedAt >= attempt.CheckpointedAt && outcome.InvocationStartedAt <= outcome.ObservedAt, turn,
                "Post-entry observations require a start time and no non-dispatch reason.");
            if (outcome.Observation == ToolObservation.Returned)
            {
                Require(outcome.ResultCaptured || outcome.CaptureError is not null, turn, "A returned value must be captured or report capture loss.");
            }
            else
            {
                Require(outcome.Error is not null, turn, "Throw/cancellation observations require a diagnostic.");
            }
        }
    }

    private static void ValidateReviewVersions(ExecutionTurnRecord turn, Guid turnId, long executionVersion, long reviewVersion)
    {
        if (turnId == Guid.Empty)
        {
            throw new ArgumentException("Turn ID must not be empty.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(executionVersion);
        ArgumentOutOfRangeException.ThrowIfNegative(reviewVersion);
        if (turnId != turn.Identity.TurnId)
        {
            throw new KeyNotFoundException("Execution turn not found.");
        }

        if (executionVersion != turn.Version || reviewVersion != turn.ReviewVersion)
        {
            throw new JournalConcurrencyConflictException(turnId, "Execution or review version does not match.");
        }
    }

    private static void Require(bool condition, ExecutionTurnRecord turn, string message)
    {
        if (!condition)
        {
            throw new JournalInvalidTransitionException(turn.Identity.TurnId, message);
        }
    }
}