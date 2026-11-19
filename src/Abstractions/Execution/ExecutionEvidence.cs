using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution
{
    /// <summary>
    /// Flattened diagnostic; never persist live exceptions or arbitrary Exception.Data.
    /// </summary>
    public sealed record ToolErrorDiagnostic(string Type, string Message, string? StackTrace = null, string? Code = null);
    
    public sealed record EvidenceCaptureError(string Stage, string Type, string Message, string? ContentPath = null);

    /// <summary>
    /// A call issued by a successfully collected turn response. Submit the reference to that turn.
    /// </summary>
    public sealed record ToolCallReference
    {
        internal ToolCallReference(Guid turnId, ToolCallPosition position, FunctionCallContent call)
        {
            this.TurnId = turnId;
            this.Position = position;
            this.Call = call;
        }

        public Guid TurnId { get; }
        public FunctionCallContent Call { get; }
        public int ModelRequestIndex => this.Position.ModelRequestIndex;
        public int MessageIndex => this.Position.MessageIndex;
        public int ContentIndex => this.Position.ContentIndex;
        public int CallOccurrenceIndex => this.Position.CallOccurrenceIndex;
        internal ToolCallPosition Position { get; }
    }

    /// <summary>
    /// The first causal interruption. Cleanup failures are recorded separately on the turn.
    /// </summary>
    internal sealed record TurnInterruption(
        TurnInterruptionReason Reason, DateTimeOffset ObservedAt,
        ToolErrorDiagnostic? Error = null, EvidenceCaptureError? CaptureError = null);

    /// <summary>
    /// Detached current-turn capture, excluding baseline history and live SDK raw representations.
    /// PartialUpdates retain request-local arrival order; they do not establish invocation eligibility.
    /// Stores must detach mutable AI content on both writes and reads using versioned capture.
    /// </summary>
    internal sealed record TurnTranscriptSnapshot(
        int PayloadVersion, long Sequence, DateTimeOffset CapturedAt,
        IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ChatResponseUpdate> PartialUpdates,
        IReadOnlyList<EvidenceCaptureError> CaptureErrors, int? ActiveModelRequestIndex = null, bool StreamCompleted = false)
    {
        public const int CurrentPayloadVersion = 1;
    }

    /// <summary>
    /// Arguments captured before entry. CallId is correlation data and is never a unique key.
    /// </summary>
    internal sealed record ToolInvocationCheckpoint(
        Guid AttemptId, JournaledTurnIdentity Identity, ToolCallPosition Position, string? CallId,
        string ToolName, IReadOnlyDictionary<string, object?>? Arguments, DateTimeOffset CheckpointedAt)
    {
        /// <summary>Every explicit submission allocates an attempt, including identical repeated calls.</summary>
        public static ToolInvocationCheckpoint Create(
            JournaledTurnIdentity identity, ToolCallPosition position, FunctionCallContent call, DateTimeOffset checkpointedAt)
        {
            ArgumentNullException.ThrowIfNull(identity);
            ArgumentNullException.ThrowIfNull(position);
            ArgumentNullException.ThrowIfNull(call);
            return new(Guid.NewGuid(), identity, position, call.CallId, call.Name,
                call.Arguments is null ? null : new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
                    new Dictionary<string, object?>(call.Arguments)), checkpointedAt);
        }
    }

    /// <summary>
    /// A terminal observation. ResultCaptured distinguishes returned null from capture loss.
    /// NotInvoked requires a reason and no start time; post-entry observations require a start time.
    /// Results are structured capture values; never fall back to arbitrary result ToString().
    /// </summary>
    internal sealed record ToolInvocationOutcome(
        Guid AttemptId, ToolObservation Observation, NotInvokedReason? NotInvokedReason,
        DateTimeOffset? InvocationStartedAt, DateTimeOffset ObservedAt,
        object? Result = null, bool ResultCaptured = false,
        ToolErrorDiagnostic? Error = null, EvidenceCaptureError? CaptureError = null);

    /// <summary>
    /// One globally unique attempt. Initial non-dispatch has no checkpoint timestamp; confirmed
    /// pre-entry cancellation retains the original checkpoint timestamp on the same attempt.
    /// A checkpoint without an outcome is unknown, including after restart/interruption.
    /// </summary>
    internal sealed record ToolExecutionRecord(
        Guid AttemptId, JournaledTurnIdentity Identity, ToolCallPosition Position, string? CallId,
        string ToolName, IReadOnlyDictionary<string, object?>? Arguments,
        ToolDispatchState DispatchState, DateTimeOffset? CheckpointedAt, DateTimeOffset RecordedAt,
        long AttemptSequence, ToolInvocationOutcome? Outcome = null, EvidenceCaptureError? ReadError = null);

    internal sealed record ExecutionReviewAcknowledgement(
        string ReviewerId, DateTimeOffset ReviewedAt, long ReviewedExecutionVersion,
        string? Note, long ReviewVersion);

    /// <summary>
    /// Execution Version starts at zero and advances once per execution mutation. UpdatedAt initially
    /// is the later of creation and initial capture. Snapshot and
    /// attempt sequences independently start at zero. ReviewVersion starts at zero before review.
    /// Interrupted/completed turns are terminal; review operations never advance execution Version.
    /// </summary>
    internal sealed record ExecutionTurnRecord(
        JournaledTurnIdentity Identity, ExecutionPersistenceMode PersistenceMode, ExecutionTurnStatus Status,
        long Version, int? BaseMessageCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
        DateTimeOffset? CompletedAt, IReadOnlyList<TurnTranscriptSnapshot> Snapshots,
        TurnInterruption? Interruption = null, ExecutionReviewAcknowledgement? Acknowledgement = null,
        IReadOnlyList<ToolErrorDiagnostic>? CleanupErrors = null)
    {
        public long ReviewVersion => this.Acknowledgement?.ReviewVersion ?? 0;
        public bool IsReviewCurrent => this.Acknowledgement?.ReviewedExecutionVersion == this.Version;
    }
}
