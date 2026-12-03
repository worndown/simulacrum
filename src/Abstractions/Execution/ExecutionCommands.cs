namespace Simulacrum.AI.Execution;

/// <summary>
/// Describes the identity and initial evidence used to create an active execution turn.
/// </summary>
/// <param name="Identity">The turn, conversation, and execution owner identifiers.</param>
/// <param name="PersistenceMode">The history persistence mode of the execution scope.</param>
/// <param name="BaseMessageCount">The baseline conversation history count, when applicable.</param>
/// <param name="InitialSnapshot">The initial current-turn transcript snapshot.</param>
/// <param name="CreatedAt">The turn creation time.</param>
internal sealed record BeginExecutionTurn(
    JournaledTurnIdentity Identity, ExecutionPersistenceMode PersistenceMode, int? BaseMessageCount,
    TurnTranscriptSnapshot InitialSnapshot, DateTimeOffset CreatedAt);

/// <summary>
/// Required owner/execution CAS token. Snapshot.Sequence must be the next sequence, and timestamps
/// must not regress. Validation and mutation occur in one backend transaction; no tool-layer retry
/// follows an ambiguous storage acknowledgement. Missing turns raise KeyNotFoundException.
/// </summary>
/// <param name="TurnId">The identifier of the turn being updated.</param>
/// <param name="OwnerId">The required execution owner identifier.</param>
/// <param name="ExpectedVersion">The required current execution revision.</param>
/// <param name="Snapshot">The next transcript snapshot to persist with the update.</param>
/// <param name="UpdatedAt">The execution update time.</param>
internal sealed record ExecutionWrite(
    Guid TurnId, string OwnerId, long ExpectedVersion, TurnTranscriptSnapshot Snapshot, DateTimeOffset UpdatedAt);
