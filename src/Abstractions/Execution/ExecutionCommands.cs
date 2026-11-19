namespace Simulacrum.AI.Execution
{
    internal sealed record BeginExecutionTurn(
        JournaledTurnIdentity Identity, ExecutionPersistenceMode PersistenceMode, int? BaseMessageCount,
        TurnTranscriptSnapshot InitialSnapshot, DateTimeOffset CreatedAt);

    /// <summary>
    /// Required owner/execution CAS token. Snapshot.Sequence must be the next sequence, and timestamps
    /// must not regress. Validation and mutation occur in one backend transaction; no tool-layer retry
    /// follows an ambiguous storage acknowledgement. Missing turns raise KeyNotFoundException.
    /// </summary>
    internal sealed record ExecutionWrite(
        Guid TurnId, string OwnerId, long ExpectedVersion, TurnTranscriptSnapshot Snapshot, DateTimeOffset UpdatedAt);
}
