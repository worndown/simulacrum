using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

/// <summary>
/// Detached evidence at a persisted boundary. Payload encoding/versioning is internal.
/// </summary>
public sealed record ExecutionSnapshot
{
    internal ExecutionSnapshot(TurnTranscriptSnapshot snapshot)
    {
        this.Sequence = snapshot.Sequence;
        this.CapturedAt = snapshot.CapturedAt;
        this.Messages = Array.AsReadOnly(snapshot.Messages.ToArray());
        this.PartialUpdates = Array.AsReadOnly(snapshot.PartialUpdates.ToArray());
        this.CaptureErrors = Array.AsReadOnly(snapshot.CaptureErrors.ToArray());
        this.ActiveModelRequestIndex = snapshot.ActiveModelRequestIndex;
        this.StreamCompleted = snapshot.StreamCompleted;
    }

    /// <summary>
    /// Gets the zero-based snapshot sequence within the turn.
    /// </summary>
    public long Sequence { get; }

    /// <summary>
    /// Gets the time at which the snapshot was captured.
    /// </summary>
    public DateTimeOffset CapturedAt { get; }

    /// <summary>
    /// Gets the captured current-turn messages, excluding baseline conversation history.
    /// </summary>
    public IReadOnlyList<ChatMessage> Messages { get; }

    /// <summary>
    /// Gets the captured streaming updates in request-local arrival order.
    /// </summary>
    public IReadOnlyList<ChatResponseUpdate> PartialUpdates { get; }

    /// <summary>
    /// Gets errors encountered while capturing the snapshot's evidence.
    /// </summary>
    public IReadOnlyList<EvidenceCaptureError> CaptureErrors { get; }

    /// <summary>
    /// Gets the zero-based index of an unfinished model request, or null if no request is active.
    /// </summary>
    public int? ActiveModelRequestIndex { get; }

    /// <summary>
    /// Gets whether the captured stream completed successfully.
    /// </summary>
    public bool StreamCompleted { get; }
}

/// <summary>
/// One observed attempt, flattened for review. Observations make no external-effect guarantee.
/// </summary>
public sealed record ToolExecutionReview
{
    /// <summary>
    /// The advisory shown when a tool attempt has no recorded terminal outcome.
    /// </summary>
    public const string UnknownOutcomeAdvisory = "A tool may already have run; check its outcome before requesting another execution.";

    private ToolExecutionReview(ToolExecutionRecord execution, ExecutionTurnStatus status)
    {
        this.AttemptId = execution.AttemptId;
        this.AttemptSequence = execution.AttemptSequence;
        this.CallId = execution.CallId;
        this.ToolName = execution.ToolName;
        this.Arguments = execution.Arguments;
        this.ModelRequestIndex = execution.Position.ModelRequestIndex;
        this.MessageIndex = execution.Position.MessageIndex;
        this.ContentIndex = execution.Position.ContentIndex;
        this.CallOccurrenceIndex = execution.Position.CallOccurrenceIndex;
        this.CheckpointedAt = execution.CheckpointedAt;
        this.RecordedAt = execution.RecordedAt;
        this.Observation = execution.Outcome?.Observation ?? ToolObservation.OutcomeUnknown;
        this.NotInvokedReason = execution.Outcome?.NotInvokedReason;
        this.InvocationStartedAt = execution.Outcome?.InvocationStartedAt;
        this.ObservedAt = execution.Outcome?.ObservedAt;
        this.Result = execution.Outcome?.Result;
        this.ResultCaptured = execution.Outcome?.ResultCaptured ?? false;
        this.Error = execution.Outcome?.Error;
        this.CaptureError = execution.Outcome?.CaptureError ?? execution.ReadError;
        string? advisory = this.Observation switch
        {
            ToolObservation.OutcomeUnknown => UnknownOutcomeAdvisory,
            ToolObservation.NotInvoked => this.NotInvokedReason switch
            {
                Execution.NotInvokedReason.MissingTool => "The tool was not invoked because it was not available.",
                Execution.NotInvokedReason.CancelledBeforeDispatch => "The tool was not invoked because cancellation was observed before dispatch.",
                Execution.NotInvokedReason.LocalPreflightFailed => "The tool was not invoked because local preflight failed.",
                _ => null,
            },
            ToolObservation.Threw or ToolObservation.Cancelled => "External effects may still have occurred.",
            _ => null,
        };
        this.Advisory = status != ExecutionTurnStatus.Completed &&
            this.Observation != ToolObservation.OutcomeUnknown
            ? (advisory is null ? "" : advisory + " ") +
                "The tool observation was recorded while the response or turn was interrupted or remained incomplete."
            : advisory;
    }

    internal static ToolExecutionReview FromRecord(ToolExecutionRecord execution, ExecutionTurnStatus status = ExecutionTurnStatus.Active)
        => new(execution, status);

    /// <summary>
    /// Gets the globally unique identifier allocated for this tool submission.
    /// </summary>
    public Guid AttemptId { get; }

    /// <summary>
    /// Gets the zero-based attempt sequence within the turn.
    /// </summary>
    public long AttemptSequence { get; }

    /// <summary>
    /// Gets the provider's call correlation identifier, which may be absent or reused.
    /// </summary>
    public string? CallId { get; }

    /// <summary>
    /// Gets the name of the requested tool.
    /// </summary>
    public string ToolName { get; }

    /// <summary>
    /// Gets the captured tool arguments, when available.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Arguments { get; }

    /// <summary>
    /// Gets the zero-based model request index within the turn.
    /// </summary>
    public int ModelRequestIndex { get; }

    /// <summary>
    /// Gets the zero-based message index within the model response.
    /// </summary>
    public int MessageIndex { get; }

    /// <summary>
    /// Gets the zero-based content index within the response message.
    /// </summary>
    public int ContentIndex { get; }

    /// <summary>
    /// Gets the zero-based call occurrence index within the model response, including duplicate calls.
    /// </summary>
    public int CallOccurrenceIndex { get; }

    /// <summary>
    /// Gets the time at which dispatch was checkpointed, or null if no checkpoint was created.
    /// </summary>
    public DateTimeOffset? CheckpointedAt { get; }

    /// <summary>
    /// Gets the time at which the attempt was first recorded.
    /// </summary>
    public DateTimeOffset RecordedAt { get; }

    /// <summary>
    /// Gets the recorded tool outcome, or <see cref="ToolObservation.OutcomeUnknown"/> when no terminal observation exists.
    /// </summary>
    public ToolObservation Observation { get; }

    /// <summary>
    /// Gets the reason the tool was not invoked, when applicable.
    /// </summary>
    public NotInvokedReason? NotInvokedReason { get; }

    /// <summary>
    /// Gets the recorded invocation start time, when the tool was entered.
    /// </summary>
    public DateTimeOffset? InvocationStartedAt { get; }

    /// <summary>
    /// Gets the time at which the terminal outcome was observed, when available.
    /// </summary>
    public DateTimeOffset? ObservedAt { get; }

    /// <summary>
    /// Gets the captured result value; use <see cref="ResultCaptured"/> to distinguish a null result from capture loss.
    /// </summary>
    public object? Result { get; }

    /// <summary>
    /// Gets whether the result was captured, including a result whose value is null.
    /// </summary>
    public bool ResultCaptured { get; }

    /// <summary>
    /// Gets the captured invocation error, when available.
    /// </summary>
    public ToolErrorDiagnostic? Error { get; }

    /// <summary>
    /// Gets an error encountered while capturing or reading the attempt's evidence, when available.
    /// </summary>
    public EvidenceCaptureError? CaptureError { get; }

    /// <summary>
    /// Gets guidance about uncertainty in the outcome or the completion of the turn, when applicable.
    /// </summary>
    public string? Advisory { get; }
}

/// <summary>
/// A detached review revision issued by the journal, with no writable execution protocol.
/// </summary>
public sealed record ExecutionReviewRecord
{
    internal ExecutionReviewRecord(ExecutionTurnRecord turn, IReadOnlyList<ToolExecutionReview> attempts)
    {
        this.Turn = turn;
        this.Attempts = Array.AsReadOnly(attempts.ToArray());
        this.Snapshots = Array.AsReadOnly(turn.Snapshots.Select(s => new ExecutionSnapshot(s)).ToArray());
    }

    internal ExecutionTurnRecord Turn { get; }
    internal IToolExecutionJournalStore? Origin { get; private init; }
    internal ExecutionReviewRecord FromJournal(IToolExecutionJournalStore store) => this with { Origin = store };

    /// <summary>
    /// Gets the identifier of the reviewed execution turn.
    /// </summary>
    public Guid TurnId => this.Turn.Identity.TurnId;

    /// <summary>
    /// Gets the associated conversation identifier, when available.
    /// </summary>
    public Guid? ConversationId => this.Turn.Identity.ConversationId;

    /// <summary>
    /// Gets the execution owner identifier captured for the turn; it does not represent a lease.
    /// </summary>
    public string OwnerId => this.Turn.Identity.OwnerId;

    /// <summary>
    /// Gets the persistence mode used by the execution scope.
    /// </summary>
    public ExecutionPersistenceMode PersistenceMode => this.Turn.PersistenceMode;

    /// <summary>
    /// Gets the execution turn's current lifecycle status.
    /// </summary>
    public ExecutionTurnStatus Status => this.Turn.Status;

    /// <summary>
    /// Gets the execution evidence revision used to check acknowledgement and purge operations.
    /// </summary>
    public long ExecutionVersion => this.Turn.Version;

    /// <summary>
    /// Gets the acknowledgement revision, or zero if the turn has not been reviewed.
    /// </summary>
    public long ReviewVersion => this.Turn.ReviewVersion;

    /// <summary>
    /// Gets the time at which the execution turn was created.
    /// </summary>
    public DateTimeOffset CreatedAt => this.Turn.CreatedAt;

    /// <summary>
    /// Gets the time of the latest execution evidence update.
    /// </summary>
    public DateTimeOffset UpdatedAt => this.Turn.UpdatedAt;

    /// <summary>
    /// Gets the time at which the turn completed, when available.
    /// </summary>
    public DateTimeOffset? CompletedAt => this.Turn.CompletedAt;

    /// <summary>
    /// Gets the recorded tool attempts in attempt sequence order.
    /// </summary>
    public IReadOnlyList<ToolExecutionReview> Attempts { get; }

    /// <summary>
    /// Gets the captured transcript snapshots in snapshot sequence order.
    /// </summary>
    public IReadOnlyList<ExecutionSnapshot> Snapshots { get; }

    /// <summary>
    /// Gets the first recorded cause of turn interruption, when available.
    /// </summary>
    public TurnInterruptionReason? InterruptionReason => this.Turn.Interruption?.Reason;

    /// <summary>
    /// Gets the time at which the first interruption was observed, when available.
    /// </summary>
    public DateTimeOffset? InterruptedAt => this.Turn.Interruption?.ObservedAt;

    /// <summary>
    /// Gets the error associated with the first interruption, when available.
    /// </summary>
    public ToolErrorDiagnostic? InterruptionError => this.Turn.Interruption?.Error;

    /// <summary>
    /// Gets the evidence capture error associated with the first interruption, when available.
    /// </summary>
    public EvidenceCaptureError? InterruptionCaptureError => this.Turn.Interruption?.CaptureError;

    /// <summary>
    /// Gets errors recorded during cleanup after the interruption.
    /// </summary>
    public IReadOnlyList<ToolErrorDiagnostic> CleanupErrors => this.Turn.CleanupErrors ?? [];

    /// <summary>
    /// Gets the identifier of the latest reviewer, when the turn has been acknowledged.
    /// </summary>
    public string? ReviewerId => this.Turn.Acknowledgement?.ReviewerId;

    /// <summary>
    /// Gets the time of the latest review acknowledgement, when available.
    /// </summary>
    public DateTimeOffset? ReviewedAt => this.Turn.Acknowledgement?.ReviewedAt;

    /// <summary>
    /// Gets the execution revision covered by the latest acknowledgement, when available.
    /// </summary>
    public long? ReviewedExecutionVersion => this.Turn.Acknowledgement?.ReviewedExecutionVersion;

    /// <summary>
    /// Gets the note attached to the latest review acknowledgement, when available.
    /// </summary>
    public string? ReviewNote => this.Turn.Acknowledgement?.Note;

    /// <summary>
    /// Gets whether the latest acknowledgement covers the current execution revision.
    /// </summary>
    public bool IsAcknowledgementCurrent => this.Turn.IsReviewCurrent;
}

/// <summary>
/// Default unfinished/unreviewed selection; ascending UTC update time then ordinal turn ID.
/// </summary>
/// <param name="ConversationId">An optional conversation identifier filter.</param>
/// <param name="OwnerId">An optional execution owner identifier filter.</param>
/// <param name="Status">An optional turn status filter; null selects unfinished turns.</param>
/// <param name="IncludeReviewed">Whether to include turns whose current execution revision has been acknowledged.</param>
/// <param name="PageSize">The maximum number of records to return, from 1 through 500.</param>
/// <param name="ContinuationCursor">An opaque cursor from a previous page, or null for the first page.</param>
public sealed record ExecutionReviewQuery(
    Guid? ConversationId = null, string? OwnerId = null, ExecutionTurnStatus? Status = null,
    bool IncludeReviewed = false, int PageSize = 50, string? ContinuationCursor = null)
{
    internal void Validate()
    {
        if (this.ConversationId == Guid.Empty) { throw new ArgumentException("Conversation ID must not be empty."); }
        if (this.OwnerId is not null) { ArgumentException.ThrowIfNullOrWhiteSpace(this.OwnerId); }
        if (this.Status is { } status && !Enum.IsDefined(status)) { throw new ArgumentOutOfRangeException(nameof(this.Status)); }
        if (this.PageSize is < 1 or > 500) { throw new ArgumentOutOfRangeException(nameof(this.PageSize)); }
        if (this.ContinuationCursor is not null) { ArgumentException.ThrowIfNullOrWhiteSpace(this.ContinuationCursor); }
    }
}

/// <summary>
/// Contains a page of execution reviews and an optional cursor for continuing the query.
/// </summary>
/// <param name="Records">The execution reviews selected for this page.</param>
/// <param name="NextCursor">The cursor for the next page, or null when no further page is available.</param>
public sealed record ExecutionReviewPage(IReadOnlyList<ExecutionReviewRecord> Records, string? NextCursor = null);
