using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// Persistence row for a journaled execution turn, its transcript evidence, and review acknowledgement.
/// </summary>
internal sealed class ExecutionTurnEntity
{
    /// <summary>
    /// Stable turn identifier (primary key).
    /// </summary>
    public Guid TurnId { get; set; }

    // Informational only: deliberately no relationship to conversation/history rows.
    /// <summary>
    /// Associated conversation identifier, or <c>null</c> for a standalone turn; not a foreign key.
    /// </summary>
    public Guid? ConversationId { get; set; }

    /// <summary>
    /// Identifier of the owner authorized to write execution evidence for this turn.
    /// </summary>
    public string OwnerId { get; set; } = null!;

    /// <summary>
    /// Persistence mode governing transcript storage and conversation commits.
    /// </summary>
    public ExecutionPersistenceMode PersistenceMode { get; set; }

    /// <summary>
    /// Current execution lifecycle status.
    /// </summary>
    public ExecutionTurnStatus Status { get; set; }

    /// <summary>
    /// Optimistic-concurrency version advanced by execution evidence writes.
    /// </summary>
    public long Version { get; set; }

    /// <summary>
    /// Number of conversation messages preceding this turn, when applicable.
    /// </summary>
    public int? BaseMessageCount { get; set; }

    /// <summary>
    /// Turn creation timestamp, stored in UTC.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Timestamp of the latest execution evidence write, stored in UTC.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// Completion timestamp, or <c>null</c> until the turn completes.
    /// </summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// Sequence number of the latest persisted transcript snapshot.
    /// </summary>
    public long LatestSnapshotSequence { get; set; }

    /// <summary>
    /// Encoding version of the serialized transcript evidence.
    /// </summary>
    public int TranscriptPayloadVersion { get; set; } = 1;

    /// <summary>
    /// Serialized transcript snapshots for this turn.
    /// </summary>
    public string TranscriptSnapshotsJson { get; set; } = null!;

    /// <summary>
    /// Reason execution was interrupted, or <c>null</c> when no interruption was recorded.
    /// </summary>
    public TurnInterruptionReason? InterruptionReason { get; set; }

    /// <summary>
    /// Serialized interruption details and cleanup errors, when present.
    /// </summary>
    public string? InterruptionJson { get; set; }

    /// <summary>
    /// Optimistic-concurrency version advanced by review acknowledgements.
    /// </summary>
    public long ReviewVersion { get; set; }

    /// <summary>
    /// Execution version covered by the latest review acknowledgement, when present.
    /// </summary>
    public long? ReviewedExecutionVersion { get; set; }

    /// <summary>
    /// Timestamp of the latest review acknowledgement, when present.
    /// </summary>
    public DateTimeOffset? ReviewedAt { get; set; }

    /// <summary>
    /// Identifier of the reviewer who last acknowledged the evidence.
    /// </summary>
    public string? ReviewerId { get; set; }

    /// <summary>
    /// Optional note attached to the latest review acknowledgement.
    /// </summary>
    public string? ReviewNote { get; set; }

    /// <summary>
    /// Tool invocation attempts belonging to this turn.
    /// </summary>
    public List<ToolExecutionEntity> Attempts { get; set; } = [];
}
