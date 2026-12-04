using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

/// <summary>
/// Flattened diagnostic; never persist live exceptions or arbitrary Exception.Data.
/// </summary>
/// <param name="Type">The exception type name.</param>
/// <param name="Message">The captured error message.</param>
/// <param name="StackTrace">The captured stack trace, when available.</param>
/// <param name="Code">An optional error code.</param>
public sealed record ToolErrorDiagnostic(string Type, string Message, string? StackTrace = null, string? Code = null);
    
/// <summary>
/// Describes a failure to capture or read execution evidence.
/// </summary>
/// <param name="Stage">The capture or read stage that failed.</param>
/// <param name="Type">The error type name.</param>
/// <param name="Message">The captured error message.</param>
/// <param name="ContentPath">The path to the affected content, when available.</param>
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

    /// <summary>
    /// Gets the identifier of the turn that issued the call.
    /// </summary>
    public Guid TurnId { get; }

    /// <summary>
    /// Gets the function call collected from the completed model response.
    /// </summary>
    public FunctionCallContent Call { get; }

    /// <summary>
    /// Gets the zero-based model request index within the turn.
    /// </summary>
    public int ModelRequestIndex => this.Position.ModelRequestIndex;

    /// <summary>
    /// Gets the zero-based message index within the model response.
    /// </summary>
    public int MessageIndex => this.Position.MessageIndex;

    /// <summary>
    /// Gets the zero-based content index within the response message.
    /// </summary>
    public int ContentIndex => this.Position.ContentIndex;

    /// <summary>
    /// Gets the zero-based call occurrence index within the model response, including duplicate calls.
    /// </summary>
    public int CallOccurrenceIndex => this.Position.CallOccurrenceIndex;
    internal ToolCallPosition Position { get; }
}

/// <summary>
/// The first causal interruption. Cleanup failures are recorded separately on the turn.
/// </summary>
/// <param name="Reason">The first observed cause of interruption.</param>
/// <param name="ObservedAt">The time at which the interruption was observed.</param>
/// <param name="Error">The interruption error, when available.</param>
/// <param name="CaptureError">The evidence capture error, when applicable.</param>
internal sealed record TurnInterruption(
    TurnInterruptionReason Reason, DateTimeOffset ObservedAt,
    ToolErrorDiagnostic? Error = null, EvidenceCaptureError? CaptureError = null);

/// <summary>
/// Detached current-turn capture, excluding baseline history and live SDK raw representations.
/// PartialUpdates retain request-local arrival order; they do not establish invocation eligibility.
/// Stores must detach mutable AI content on both writes and reads using versioned capture.
/// </summary>
/// <param name="PayloadVersion">The evidence payload format version.</param>
/// <param name="Sequence">The zero-based snapshot sequence within the turn.</param>
/// <param name="CapturedAt">The snapshot capture time.</param>
/// <param name="Messages">The current-turn messages, excluding baseline history.</param>
/// <param name="PartialUpdates">The streaming updates in request-local arrival order.</param>
/// <param name="CaptureErrors">The errors encountered while capturing evidence.</param>
/// <param name="ActiveModelRequestIndex">The zero-based index of an unfinished model request, when present.</param>
/// <param name="StreamCompleted">Whether the captured stream completed successfully.</param>
internal sealed record TurnTranscriptSnapshot(
    int PayloadVersion, long Sequence, DateTimeOffset CapturedAt,
    IReadOnlyList<ChatMessage> Messages, IReadOnlyList<ChatResponseUpdate> PartialUpdates,
    IReadOnlyList<EvidenceCaptureError> CaptureErrors, int? ActiveModelRequestIndex = null, bool StreamCompleted = false)
{
    /// <summary>
    /// The payload version used when capturing new transcript snapshots.
    /// </summary>
    public const int CurrentPayloadVersion = 1;
}

/// <summary>
/// Arguments captured before entry. CallId is correlation data and is never a unique key.
/// </summary>
/// <param name="AttemptId">The globally unique identifier of this submission.</param>
/// <param name="Identity">The turn, conversation, and execution owner identifiers.</param>
/// <param name="Position">The call's position within its completed model response.</param>
/// <param name="CallId">The provider's call correlation identifier, when present.</param>
/// <param name="ToolName">The requested tool name.</param>
/// <param name="Arguments">The arguments captured before tool entry.</param>
/// <param name="CheckpointedAt">The time at which dispatch was checkpointed.</param>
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
/// <param name="AttemptId">The identifier of the observed attempt.</param>
/// <param name="Observation">The terminal invocation outcome.</param>
/// <param name="NotInvokedReason">The non-dispatch reason, when the tool was not entered.</param>
/// <param name="InvocationStartedAt">The invocation start time, when the tool was entered.</param>
/// <param name="ObservedAt">The terminal observation time.</param>
/// <param name="Result">The captured result value, when available.</param>
/// <param name="ResultCaptured">Whether the result was captured, including a null value.</param>
/// <param name="Error">The invocation error diagnostic, when available.</param>
/// <param name="CaptureError">The error encountered while capturing the outcome, when available.</param>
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
/// <param name="AttemptId">The globally unique identifier of this submission.</param>
/// <param name="Identity">The turn, conversation, and execution owner identifiers.</param>
/// <param name="Position">The call's position within its completed model response.</param>
/// <param name="CallId">The provider's call correlation identifier, when present.</param>
/// <param name="ToolName">The requested tool name.</param>
/// <param name="Arguments">The captured tool arguments, when available.</param>
/// <param name="DispatchState">Whether dispatch was checkpointed or the tool was not invoked.</param>
/// <param name="CheckpointedAt">The dispatch checkpoint time, when a checkpoint exists.</param>
/// <param name="RecordedAt">The time at which the attempt was first recorded.</param>
/// <param name="AttemptSequence">The zero-based attempt sequence within the turn.</param>
/// <param name="Outcome">The terminal observation, when one has been persisted.</param>
/// <param name="ReadError">The error encountered while reading captured evidence, when available.</param>
internal sealed record ToolExecutionRecord(
    Guid AttemptId, JournaledTurnIdentity Identity, ToolCallPosition Position, string? CallId,
    string ToolName, IReadOnlyDictionary<string, object?>? Arguments,
    ToolDispatchState DispatchState, DateTimeOffset? CheckpointedAt, DateTimeOffset RecordedAt,
    long AttemptSequence, ToolInvocationOutcome? Outcome = null, EvidenceCaptureError? ReadError = null);

/// <summary>
/// Records the reviewer and execution revision covered by a review acknowledgement.
/// </summary>
/// <param name="ReviewerId">The reviewer identifier.</param>
/// <param name="ReviewedAt">The acknowledgement time.</param>
/// <param name="ReviewedExecutionVersion">The execution revision acknowledged by the reviewer.</param>
/// <param name="Note">The optional review note.</param>
/// <param name="ReviewVersion">The acknowledgement revision.</param>
internal sealed record ExecutionReviewAcknowledgement(
    string ReviewerId, DateTimeOffset ReviewedAt, long ReviewedExecutionVersion,
    string? Note, long ReviewVersion);

/// <summary>
/// Execution Version starts at zero and advances once per execution mutation. UpdatedAt initially
/// is the later of creation and initial capture. Snapshot and
/// attempt sequences independently start at zero. ReviewVersion starts at zero before review.
/// Interrupted/completed turns are terminal; review operations never advance execution Version.
/// </summary>
/// <param name="Identity">The turn, conversation, and execution owner identifiers.</param>
/// <param name="PersistenceMode">The history persistence mode of the execution scope.</param>
/// <param name="Status">The execution turn's lifecycle status.</param>
/// <param name="Version">The execution evidence revision.</param>
/// <param name="BaseMessageCount">The baseline conversation history count, when applicable.</param>
/// <param name="CreatedAt">The turn creation time.</param>
/// <param name="UpdatedAt">The latest execution evidence update time.</param>
/// <param name="CompletedAt">The successful completion time, when available.</param>
/// <param name="Snapshots">The transcript snapshots in sequence order.</param>
/// <param name="Interruption">The first recorded interruption, when available.</param>
/// <param name="Acknowledgement">The latest review acknowledgement, when available.</param>
/// <param name="CleanupErrors">The errors recorded during interruption cleanup, when available.</param>
internal sealed record ExecutionTurnRecord(
    JournaledTurnIdentity Identity, ExecutionPersistenceMode PersistenceMode, ExecutionTurnStatus Status,
    long Version, int? BaseMessageCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt, IReadOnlyList<TurnTranscriptSnapshot> Snapshots,
    TurnInterruption? Interruption = null, ExecutionReviewAcknowledgement? Acknowledgement = null,
    IReadOnlyList<ToolErrorDiagnostic>? CleanupErrors = null)
{
    /// <summary>
    /// Gets the acknowledgement revision, or zero if the turn has not been reviewed.
    /// </summary>
    public long ReviewVersion => this.Acknowledgement?.ReviewVersion ?? 0;

    /// <summary>
    /// Gets whether the acknowledgement covers the current execution revision.
    /// </summary>
    public bool IsReviewCurrent => this.Acknowledgement?.ReviewedExecutionVersion == this.Version;
}
