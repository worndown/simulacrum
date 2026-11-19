namespace Simulacrum.AI.Execution
{
    public sealed record JournalPurgeResult(long PurgedTurns, long PurgedToolExecutions, long SkippedActiveTurns);

    /// <summary>
    /// Internal optional capability; conversation existence is evaluated by the same backend transaction.
    /// </summary>
    internal interface IJournalOrphanMaintenanceStore
    {
        Task<JournalPurgeResult> PurgeOrphanedAsync(OrphanedJournalPurgeRequest request, CancellationToken cancellationToken = default);
    }

    internal sealed record OrphanedJournalPurgeRequest(bool AllowActiveTurns = false, DateTimeOffset? CreatedBefore = null)
    {
        public bool IsCandidate(ExecutionTurnRecord turn, bool conversationExists)
            => turn.PersistenceMode == ExecutionPersistenceMode.ConversationStore && turn.Identity.ConversationId is not null &&
                !conversationExists && (this.CreatedBefore is null || turn.CreatedAt < this.CreatedBefore.Value);

        public bool CanPurge(ExecutionTurnRecord turn, bool conversationExists)
            => this.IsCandidate(turn, conversationExists) && (this.AllowActiveTurns || turn.Status != ExecutionTurnStatus.Active);
    }
}
