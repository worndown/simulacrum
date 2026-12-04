using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

/// <summary>
/// Shared local/MCP AIFunction invocation boundary. A null context preserves non-journaled behavior.
/// Each submission is a fresh attempt; no deduplication, retry, replay, or effect rollback is implied.
/// </summary>
internal interface IToolExecutor
{
    /// <summary>
    /// Invokes a matching function as a fresh attempt, recording required evidence when a context is supplied.
    /// </summary>
    Task<FunctionResultContent> InvokeAsync(
        FunctionCallContent call, ChatOptions? options, ToolCallPosition position,
        IToolExecutionContext? context = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Explicit scope context; never ambient/static/AsyncLocal. Checkpoints use request cancellation.
/// After entry, outcome and interruption cleanup share an independent bounded budget (default 5s).
/// A required write/capture failure stops every later invocation and model continuation.
/// </summary>
internal interface IToolExecutionContext
{
    /// <summary>
    /// Gets the turn and owner identity for the execution scope.
    /// </summary>
    JournaledTurnIdentity Identity { get; }
    /// <summary>
    /// Starts an independent cleanup budget on first use, then returns that same token during
    /// unwinding. The scope owns/disposes its source only after outcome and interruption cleanup;
    /// successful invocation completion releases it before the next operation. Never link it to
    /// request cancellation or reset it in a nested finally. The function await uses no such timer.
    /// </summary>
    CancellationToken GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider);

    /// <summary>
    /// Persists a fresh invocation checkpoint and the current transcript before tool entry.
    /// </summary>
    Task<ToolInvocationCheckpoint> CheckpointInvocationAsync(
        FunctionCallContent call, ToolCallPosition position, CancellationToken cancellationToken);

    /// <summary>
    /// Records a fresh attempt that was not dispatched, together with its reason and optional function result.
    /// </summary>
    Task RecordNotInvokedAsync(
        FunctionCallContent call, ToolCallPosition position, NotInvokedReason reason,
        FunctionResultContent? result, CancellationToken cancellationToken);

    /// <summary>
    /// Persists a checkpointed attempt's terminal observation and optional function result.
    /// </summary>
    Task RecordOutcomeAsync(
        ToolInvocationOutcome outcome, FunctionResultContent? result, CancellationToken cancellationToken);
}
