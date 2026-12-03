namespace Simulacrum.AI.Execution;

/// <summary>
/// Independent invocation evidence, outside ordinary history/search and retained on conversation
/// deletion. All reads/writes return detached capture records. Required writes fail closed.
/// Implementations must validate ownership, execution/review revisions, and legal transitions
/// atomically, with a globally unique AttemptId constraint and no transaction across invocation.
/// </summary>
internal interface IToolExecutionJournalStore
{
    /// <summary>
    /// Insert Active with version/snapshot sequence zero; reject reused TurnId.
    /// </summary>
    Task<ExecutionTurnRecord> BeginTurnAsync(BeginExecutionTurn request, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Persists the next transcript snapshot and advances the active turn's execution revision atomically.
    /// </summary>
    Task<ExecutionTurnRecord> SaveSnapshotAsync(ExecutionWrite write, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Persist checkpoint and snapshot together before entry; allow only one unresolved attempt.
    /// </summary>
    Task<ExecutionTurnRecord> CheckpointInvocationAsync(ExecutionWrite write, ToolInvocationCheckpoint checkpoint, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Persists a new non-dispatched attempt, its terminal observation, and the correlated snapshot together.
    /// </summary>
    Task<ExecutionTurnRecord> RecordNotInvokedAsync(ExecutionWrite write, Microsoft.Extensions.AI.FunctionCallContent call,
        ToolCallPosition position, ToolInvocationOutcome outcome, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Set one previously unresolved outcome and correlated snapshot together, without overwriting.
    /// </summary>
    Task<ExecutionTurnRecord> RecordOutcomeAsync(ExecutionWrite write, ToolInvocationOutcome outcome, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Retain the first interruption and unresolved evidence; never infer a cancellation outcome.
    /// </summary>
    Task<ExecutionTurnRecord> InterruptTurnAsync(ExecutionWrite write, TurnInterruption interruption,
        IReadOnlyList<ToolErrorDiagnostic>? cleanupErrors = null, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Raw/InMemory only. Store-backed turns require the optional atomic conversation capability.
    /// </summary>
    Task<ExecutionTurnRecord> CompleteTurnAsync(ExecutionWrite write, bool exchangeComplete, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Gets detached execution evidence for a turn, or null if the turn does not exist.
    /// </summary>
    Task<ExecutionReviewRecord?> GetReviewAsync(Guid turnId, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Read only: default unfinished/unreviewed selection. Never execute or take ownership.
    /// </summary>
    Task<ExecutionReviewPage> QueryReviewsAsync(ExecutionReviewQuery query, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// CAS both revisions; advance only ReviewVersion. Review certifies no effects or execution consent.
    /// </summary>
    Task AcknowledgeReviewAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion,
        string reviewerId, string? note = null, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Explicit atomic deletion; CAS both revisions, active opt-in, missing turn is an error.
    /// </summary>
    Task PurgeAsync(Guid turnId, long expectedExecutionVersion, long expectedReviewVersion,
        bool allowActiveTurn = false, CancellationToken cancellationToken = default);
}
