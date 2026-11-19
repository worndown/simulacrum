using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution
{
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

        public long Sequence { get; }
        public DateTimeOffset CapturedAt { get; }
        public IReadOnlyList<ChatMessage> Messages { get; }
        public IReadOnlyList<ChatResponseUpdate> PartialUpdates { get; }
        public IReadOnlyList<EvidenceCaptureError> CaptureErrors { get; }
        public int? ActiveModelRequestIndex { get; }
        public bool StreamCompleted { get; }
    }

    /// <summary>
    /// One observed attempt, flattened for review. Observations make no external-effect guarantee.
    /// </summary>
    public sealed record ToolExecutionReview
    {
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

        public Guid AttemptId { get; }
        public long AttemptSequence { get; }
        public string? CallId { get; }
        public string ToolName { get; }
        public IReadOnlyDictionary<string, object?>? Arguments { get; }
        public int ModelRequestIndex { get; }
        public int MessageIndex { get; }
        public int ContentIndex { get; }
        public int CallOccurrenceIndex { get; }
        public DateTimeOffset? CheckpointedAt { get; }
        public DateTimeOffset RecordedAt { get; }
        public ToolObservation Observation { get; }
        public NotInvokedReason? NotInvokedReason { get; }
        public DateTimeOffset? InvocationStartedAt { get; }
        public DateTimeOffset? ObservedAt { get; }
        public object? Result { get; }
        public bool ResultCaptured { get; }
        public ToolErrorDiagnostic? Error { get; }
        public EvidenceCaptureError? CaptureError { get; }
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

        public Guid TurnId => this.Turn.Identity.TurnId;
        public Guid? ConversationId => this.Turn.Identity.ConversationId;
        public string OwnerId => this.Turn.Identity.OwnerId;
        public ExecutionPersistenceMode PersistenceMode => this.Turn.PersistenceMode;
        public ExecutionTurnStatus Status => this.Turn.Status;
        public long ExecutionVersion => this.Turn.Version;
        public long ReviewVersion => this.Turn.ReviewVersion;
        public DateTimeOffset CreatedAt => this.Turn.CreatedAt;
        public DateTimeOffset UpdatedAt => this.Turn.UpdatedAt;
        public DateTimeOffset? CompletedAt => this.Turn.CompletedAt;
        public IReadOnlyList<ToolExecutionReview> Attempts { get; }
        public IReadOnlyList<ExecutionSnapshot> Snapshots { get; }
        public TurnInterruptionReason? InterruptionReason => this.Turn.Interruption?.Reason;
        public DateTimeOffset? InterruptedAt => this.Turn.Interruption?.ObservedAt;
        public ToolErrorDiagnostic? InterruptionError => this.Turn.Interruption?.Error;
        public EvidenceCaptureError? InterruptionCaptureError => this.Turn.Interruption?.CaptureError;
        public IReadOnlyList<ToolErrorDiagnostic> CleanupErrors => this.Turn.CleanupErrors ?? [];
        public string? ReviewerId => this.Turn.Acknowledgement?.ReviewerId;
        public DateTimeOffset? ReviewedAt => this.Turn.Acknowledgement?.ReviewedAt;
        public long? ReviewedExecutionVersion => this.Turn.Acknowledgement?.ReviewedExecutionVersion;
        public string? ReviewNote => this.Turn.Acknowledgement?.Note;
        public bool IsAcknowledgementCurrent => this.Turn.IsReviewCurrent;
    }

    /// <summary>
    /// Default unfinished/unreviewed selection; ascending UTC update time then ordinal turn ID.
    /// </summary>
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

    public sealed record ExecutionReviewPage(IReadOnlyList<ExecutionReviewRecord> Records, string? NextCursor = null);
}
