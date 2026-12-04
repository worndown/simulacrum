using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Tests.Execution;

// Test-only operation notation lets the state model compare failed and successful transitions.
// The production protocol uses one ExecutionWrite token and operation-specific method parameters.
internal abstract record ExecutionTurnMutation(
    Guid TurnId,
    string OwnerId,
    long ExpectedVersion,
    TurnTranscriptSnapshot Snapshot,
    DateTimeOffset UpdatedAt)
{
    public ExecutionWrite Write => new(this.TurnId, this.OwnerId, this.ExpectedVersion, this.Snapshot, this.UpdatedAt);
}

internal sealed record SaveTurnSnapshot(Guid TurnId, string OwnerId, long ExpectedVersion, TurnTranscriptSnapshot Snapshot, DateTimeOffset UpdatedAt)
    : ExecutionTurnMutation(TurnId, OwnerId, ExpectedVersion, Snapshot, UpdatedAt);

internal sealed record CheckpointToolInvocation(
    Guid TurnId,
    string OwnerId,
    long ExpectedVersion,
    TurnTranscriptSnapshot Snapshot,
    DateTimeOffset UpdatedAt,
    ToolInvocationCheckpoint Checkpoint)
    : ExecutionTurnMutation(TurnId, OwnerId, ExpectedVersion, Snapshot, UpdatedAt);

internal sealed record RecordNotInvokedTool(
    Guid TurnId,
    string OwnerId,
    long ExpectedVersion,
    TurnTranscriptSnapshot Snapshot,
    DateTimeOffset UpdatedAt,
    Guid AttemptId,
    ToolCallPosition Position,
    string? CallId,
    string ToolName,
    IReadOnlyDictionary<string, object?>? Arguments,
    NotInvokedReason Reason,
    object? Result = null,
    bool ResultCaptured = false,
    ToolErrorDiagnostic? Error = null,
    EvidenceCaptureError? CaptureError = null)
    : ExecutionTurnMutation(TurnId, OwnerId, ExpectedVersion, Snapshot, UpdatedAt)
{
    public ToolInvocationOutcome Outcome => new(this.AttemptId, ToolObservation.NotInvoked, this.Reason, null,
        this.UpdatedAt, this.Result, this.ResultCaptured, this.Error, this.CaptureError);
}

internal sealed record RecordToolOutcome(
    Guid TurnId,
    string OwnerId,
    long ExpectedVersion,
    TurnTranscriptSnapshot Snapshot,
    DateTimeOffset UpdatedAt,
    ToolInvocationOutcome Outcome)
    : ExecutionTurnMutation(TurnId, OwnerId, ExpectedVersion, Snapshot, UpdatedAt);

internal sealed record InterruptExecutionTurn(
    Guid TurnId,
    string OwnerId,
    long ExpectedVersion,
    TurnTranscriptSnapshot Snapshot,
    DateTimeOffset UpdatedAt,
    TurnInterruption Interruption,
    IReadOnlyList<ToolErrorDiagnostic>? CleanupErrors = null)
    : ExecutionTurnMutation(TurnId, OwnerId, ExpectedVersion, Snapshot, UpdatedAt);

internal sealed record CompleteExecutionTurn(
    Guid TurnId,
    string OwnerId,
    long ExpectedVersion,
    TurnTranscriptSnapshot Snapshot,
    DateTimeOffset UpdatedAt,
    bool ExchangeComplete)
    : ExecutionTurnMutation(TurnId, OwnerId, ExpectedVersion, Snapshot, UpdatedAt);

internal sealed record AcknowledgeExecutionReview(
    Guid TurnId,
    long ExpectedExecutionVersion,
    long ExpectedReviewVersion,
    string ReviewerId,
    string? Note = null);