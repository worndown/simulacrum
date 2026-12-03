using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// Persistence row for a tool invocation attempt, its dispatch checkpoint, and observed outcome.
/// </summary>
internal sealed class ToolExecutionEntity
{
    /// <summary>
    /// Stable invocation attempt identifier (primary key).
    /// </summary>
    public Guid AttemptId { get; set; }

    /// <summary>
    /// Owning execution turn identifier (foreign key).
    /// </summary>
    public Guid TurnId { get; set; }

    /// <summary>
    /// Monotonically increasing, zero-based attempt sequence within the turn.
    /// </summary>
    public long AttemptSequence { get; set; }

    /// <summary>
    /// Zero-based model request index of the tool call within the turn.
    /// </summary>
    public int ModelRequestIndex { get; set; }

    /// <summary>
    /// Zero-based index of the message containing the tool call within the model response.
    /// </summary>
    public int MessageIndex { get; set; }

    /// <summary>
    /// Zero-based index of the tool call within the message's content parts.
    /// </summary>
    public int ContentIndex { get; set; }

    /// <summary>
    /// Zero-based call occurrence index within the model response, including duplicate calls.
    /// </summary>
    public int CallOccurrenceIndex { get; set; }

    /// <summary>
    /// Provider-supplied tool call identifier, when present.
    /// </summary>
    public string? CallId { get; set; }

    /// <summary>
    /// Name of the requested tool.
    /// </summary>
    public string ToolName { get; set; } = null!;

    /// <summary>
    /// Whether invocation was checkpointed for dispatch or recorded as not invoked.
    /// </summary>
    public ToolDispatchState DispatchState { get; set; }

    /// <summary>
    /// Reason the tool was not invoked, when applicable.
    /// </summary>
    public NotInvokedReason? NotInvokedReason { get; set; }

    /// <summary>
    /// Timestamp of the durable pre-invocation checkpoint, when present.
    /// </summary>
    public DateTimeOffset? CheckpointedAt { get; set; }

    /// <summary>
    /// Timestamp when invocation began, when known.
    /// </summary>
    public DateTimeOffset? InvocationStartedAt { get; set; }

    /// <summary>
    /// Timestamp when the invocation outcome was observed, when present.
    /// </summary>
    public DateTimeOffset? ObservedAt { get; set; }

    /// <summary>
    /// Observed invocation outcome, or <c>null</c> while unresolved.
    /// </summary>
    public ToolObservation? Observation { get; set; }

    /// <summary>
    /// Encoding version of the serialized invocation evidence.
    /// </summary>
    public int PayloadVersion { get; set; } = 1;

    /// <summary>
    /// Captured tool arguments serialized as JSON, when available.
    /// </summary>
    public string? ArgumentsJson { get; set; }

    /// <summary>
    /// Captured tool result serialized as JSON, including JSON null for a captured null result.
    /// </summary>
    public string? ResultJson { get; set; }

    /// <summary>
    /// Serialized invocation error diagnostic, when present.
    /// </summary>
    public string? ErrorJson { get; set; }

    /// <summary>
    /// Serialized evidence capture error diagnostic, when present.
    /// </summary>
    public string? CaptureErrorJson { get; set; }

    /// <summary>
    /// Whether the invocation result was successfully captured, including a null result.
    /// </summary>
    public bool ResultCaptured { get; set; }
}
