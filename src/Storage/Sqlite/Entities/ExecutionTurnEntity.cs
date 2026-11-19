using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

internal sealed class ExecutionTurnEntity
{
    public Guid TurnId { get; set; }
    // Informational only: deliberately no relationship to conversation/history rows.
    public Guid? ConversationId { get; set; }
    public string OwnerId { get; set; } = null!;
    public ExecutionPersistenceMode PersistenceMode { get; set; }
    public ExecutionTurnStatus Status { get; set; }
    public long Version { get; set; }
    public int? BaseMessageCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long LatestSnapshotSequence { get; set; }
    public int TranscriptPayloadVersion { get; set; } = 1;
    public string TranscriptSnapshotsJson { get; set; } = null!;
    public TurnInterruptionReason? InterruptionReason { get; set; }
    public string? InterruptionJson { get; set; }
    public long ReviewVersion { get; set; }
    public long? ReviewedExecutionVersion { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewerId { get; set; }
    public string? ReviewNote { get; set; }
    public List<ToolExecutionEntity> Attempts { get; set; } = [];
}
