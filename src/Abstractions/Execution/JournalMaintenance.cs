namespace Simulacrum.AI.Execution;

/// <summary>
/// Reports the execution evidence removed or skipped by an orphaned journal purge.
/// </summary>
/// <param name="PurgedTurns">The number of execution turns removed.</param>
/// <param name="PurgedToolExecutions">The number of tool attempts removed.</param>
/// <param name="SkippedActiveTurns">The number of eligible active turns retained because active deletion was disabled.</param>
public sealed record JournalPurgeResult(long PurgedTurns, long PurgedToolExecutions, long SkippedActiveTurns);

/// <summary>
/// Internal optional capability; conversation existence is evaluated by the same backend transaction.
/// </summary>
internal interface IJournalOrphanMaintenanceStore
{
    /// <summary>
    /// Removes eligible evidence for deleted conversations in the same backend transaction as the orphan check.
    /// </summary>
    Task<JournalPurgeResult> PurgeOrphanedAsync(OrphanedJournalPurgeRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Selects orphaned conversation-store evidence for deletion.
/// </summary>
/// <param name="AllowActiveTurns">Whether eligible active turns may be removed.</param>
/// <param name="CreatedBefore">An optional exclusive creation time cutoff.</param>
internal sealed record OrphanedJournalPurgeRequest(bool AllowActiveTurns = false, DateTimeOffset? CreatedBefore = null)
{
    /// <summary>
    /// Determines whether a turn belongs to a deleted conversation and meets the optional creation cutoff.
    /// </summary>
    public bool IsCandidate(ExecutionTurnRecord turn, bool conversationExists)
        => turn.PersistenceMode == ExecutionPersistenceMode.ConversationStore && turn.Identity.ConversationId is not null &&
            !conversationExists && (this.CreatedBefore is null || turn.CreatedAt < this.CreatedBefore.Value);

    /// <summary>
    /// Determines whether a candidate turn can be removed under the active-turn deletion policy.
    /// </summary>
    public bool CanPurge(ExecutionTurnRecord turn, bool conversationExists)
        => this.IsCandidate(turn, conversationExists) && (this.AllowActiveTurns || turn.Status != ExecutionTurnStatus.Active);
}
