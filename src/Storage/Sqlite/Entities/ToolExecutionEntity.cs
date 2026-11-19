using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

internal sealed class ToolExecutionEntity
{
    public Guid AttemptId { get; set; }
    public Guid TurnId { get; set; }
    public long AttemptSequence { get; set; }
    public int ModelRequestIndex { get; set; }
    public int MessageIndex { get; set; }
    public int ContentIndex { get; set; }
    public int CallOccurrenceIndex { get; set; }
    public string? CallId { get; set; }
    public string ToolName { get; set; } = null!;
    public ToolDispatchState DispatchState { get; set; }
    public NotInvokedReason? NotInvokedReason { get; set; }
    public DateTimeOffset? CheckpointedAt { get; set; }
    public DateTimeOffset? InvocationStartedAt { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
    public ToolObservation? Observation { get; set; }
    public int PayloadVersion { get; set; } = 1;
    public string? ArgumentsJson { get; set; }
    public string? ResultJson { get; set; }
    public string? ErrorJson { get; set; }
    public string? CaptureErrorJson { get; set; }
    public bool ResultCaptured { get; set; }
}
