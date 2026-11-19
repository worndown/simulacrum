using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution
{
    /// <summary>
    /// Shared local/MCP AIFunction invocation boundary. A null context preserves non-journaled behavior.
    /// Each submission is a fresh attempt; no deduplication, retry, replay, or effect rollback is implied.
    /// </summary>
    internal interface IToolExecutor
    {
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
        JournaledTurnIdentity Identity { get; }
        /// <summary>
        /// Starts an independent cleanup budget on first use, then returns that same token during
        /// unwinding. The scope owns/disposes its source only after outcome and interruption cleanup;
        /// successful invocation completion releases it before the next operation. Never link it to
        /// request cancellation or reset it in a nested finally. The function await uses no such timer.
        /// </summary>
        CancellationToken GetCleanupToken(TimeSpan timeout, TimeProvider timeProvider);
        Task<ToolInvocationCheckpoint> CheckpointInvocationAsync(
            FunctionCallContent call, ToolCallPosition position, CancellationToken cancellationToken);
        Task RecordNotInvokedAsync(
            FunctionCallContent call, ToolCallPosition position, NotInvokedReason reason,
            FunctionResultContent? result, CancellationToken cancellationToken);
        Task RecordOutcomeAsync(
            ToolInvocationOutcome outcome, FunctionResultContent? result, CancellationToken cancellationToken);
    }
}
