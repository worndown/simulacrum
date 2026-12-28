using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// The single local/MCP AIFunction boundary; persistence never enters the tool-error catch.
/// </summary>
internal sealed class ToolExecutor : IToolExecutor
{
    private readonly TimeSpan cleanupTimeout;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Initializes the executor with a time provider and validated journal cleanup options.
    /// </summary>
    public ToolExecutor(TimeProvider timeProvider, ToolExecutionJournalOptions options)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        this.timeProvider = timeProvider;
        this.cleanupTimeout = options.CleanupTimeout;
    }

    /// <summary>
    /// Invokes the matching function with optional journal checkpoints and outcome recording, returning ordinary tool errors as results.
    /// </summary>
    public async Task<FunctionResultContent> InvokeAsync(
        FunctionCallContent call, ChatOptions? options, ToolCallPosition position,
        IToolExecutionContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(position);
        ArgumentException.ThrowIfNullOrWhiteSpace(call.Name);

        using Activity? activity = ToolExecutionTelemetry.ActivitySource.StartActivity("Conversation.ToolCall");
        activity?.SetTag("tool.call.id", call.CallId);
        activity?.SetTag("tool.outcome", "not_dispatched");
        if (context is not null)
        {
            activity?.SetTag("turn.id", context.Identity.TurnId);
            activity?.SetTag("conversation.id", context.Identity.ConversationId);
        }

        (AIFunction? Function, string? Name) registration;
        try
        {
            registration = options?.Tools?.OfType<AIFunction>()
                .Select(static function => (Function: function, Name: function.Name))
                .FirstOrDefault(entry => string.Equals(entry.Name, call.Name, StringComparison.Ordinal)) ?? default;
        }
        catch (Exception)
        {
            activity?.SetTag("tool.outcome", "preflight_failed");
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }

        (AIFunction? tool, string? toolName) = registration;
        activity?.SetTag(ToolExecutionTelemetry.ToolNameTag, toolName);

        if (cancellationToken.IsCancellationRequested)
        {
            activity?.SetTag("tool.outcome", "cancelled_before_dispatch");
            OperationCanceledException cancelled = new(cancellationToken);
            if (context is not null)
            {
                await this.PersistCleanupAsync(context, "RecordNotInvoked", null, null, null, cancelled,
                        token => context.RecordNotInvokedAsync(call, position, NotInvokedReason.CancelledBeforeDispatch, null, token), activity)
                    .ConfigureAwait(false);
            }

            throw cancelled;
        }

        if (tool is null)
        {
            activity?.SetTag("tool.outcome", "missing_tool");
            activity?.SetStatus(ActivityStatusCode.Error);
            FunctionResultContent missing = new(call.CallId, $"Tool not found: {call.Name}");
            if (context is not null)
            {
                await PersistAsync(context, "RecordNotInvoked", null, null, missing, null,
                    token => context.RecordNotInvokedAsync(call, position, NotInvokedReason.MissingTool, missing, token),
                    cancellationToken, activity).ConfigureAwait(false);
            }

            return missing;
        }

        AIFunctionArguments arguments;
        Exception? preflightError = null;
        try
        {
            arguments = new AIFunctionArguments(call.Arguments);
        }
        catch (Exception error)
        {
            preflightError = error;
            arguments = null!;
        }

        if (preflightError is not null)
        {
            activity?.SetTag("tool.outcome", "preflight_failed");
            activity?.SetStatus(ActivityStatusCode.Error);
            FunctionResultContent rejected = ErrorResult(call, preflightError);
            if (context is not null)
            {
                await PersistAsync(context, "RecordNotInvoked", null, null, rejected, preflightError,
                    token => context.RecordNotInvokedAsync(call, position, NotInvokedReason.LocalPreflightFailed, rejected, token),
                    cancellationToken, activity).ConfigureAwait(false);
            }

            ExceptionDispatchInfo? cancellation = preflightError is OperationCanceledException ? ExceptionDispatchInfo.Capture(preflightError) : null;
            cancellation?.Throw();
            return rejected;
        }

        ToolInvocationCheckpoint? checkpoint = null;
        if (context is not null)
        {
            await PersistAsync(context, "CheckpointInvocation", null, null, null, null,
                async token => checkpoint = await context.CheckpointInvocationAsync(call, position, token).ConfigureAwait(false),
                cancellationToken, activity).ConfigureAwait(false);
            activity?.SetTag("attempt.id", checkpoint!.AttemptId);
        }

        // A committed checkpoint still cannot prove entry. Confirm pre-entry cancellation on that same attempt.
        await this.CheckCancellationBeforeEntryAsync(context, checkpoint, cancellationToken, activity).ConfigureAwait(false);

        DateTimeOffset startedAt = this.timeProvider.GetUtcNow();
        object? value = null;
        Exception? executionError = null;
        await this.CheckCancellationBeforeEntryAsync(context, checkpoint, cancellationToken, activity).ConfigureAwait(false);

        // Await actual completion even if the function ignores cancellation. Cleanup's timer starts afterward.
        ToolExecutionTelemetry.ToolCalls.Add(1, new KeyValuePair<string, object?>(ToolExecutionTelemetry.ToolNameTag, toolName));
        try
        {
            value = await tool.InvokeAsync(arguments, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            executionError = error;
        }

        DateTimeOffset observedAt = this.timeProvider.GetUtcNow();

        ToolObservation observation = executionError switch
        {
            null => ToolObservation.Returned,
            OperationCanceledException => ToolObservation.Cancelled,
            _ => ToolObservation.Threw
        };

        activity?.SetTag("tool.outcome", observation switch
        {
            ToolObservation.Returned => "returned",
            ToolObservation.Cancelled => "cancelled",
            _ => "threw"
        });

        if (observation == ToolObservation.Threw)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
        }

        FunctionResultContent? result = observation == ToolObservation.Cancelled
            ? null
            : executionError is null
                ? new FunctionResultContent(call.CallId, value)
                : ErrorResult(call, executionError);

        if (context is not null)
        {
            ToolInvocationOutcome outcome = new(checkpoint!.AttemptId, observation, null, startedAt, observedAt,
                result?.Result, result is not null,
                executionError is null
                    ? null
                    : new ToolErrorDiagnostic(executionError.GetType().FullName ?? executionError.GetType().Name,
                        executionError.Message, executionError.StackTrace));
            await this.PersistCleanupAsync(context, "RecordOutcome", checkpoint.AttemptId, outcome, result, executionError,
                token => context.RecordOutcomeAsync(outcome, result, token), activity).ConfigureAwait(false);
        }

        if (executionError is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(executionError).Throw();
        }

        // A late return remains Returned evidence; a cancelled request still cannot continue the turn.
        cancellationToken.ThrowIfCancellationRequested();
        if (observation == ToolObservation.Returned)
        {
            activity?.SetStatus(ActivityStatusCode.Ok);
        }

        return result!;
    }

    /// <summary>
    /// Creates a function result carrying the tool call identifier, error message, and live exception.
    /// </summary>
    private static FunctionResultContent ErrorResult(FunctionCallContent call, Exception error)
        => new(call.CallId, error.Message) { Exception = error };

    /// <summary>
    /// Executes a journal write and wraps persistence failures with the available invocation evidence.
    /// </summary>
    private static async Task PersistAsync(IToolExecutionContext context, string operation, Guid? attemptId,
        ToolInvocationOutcome? outcome, FunctionResultContent? result, Exception? executionError,
        Func<CancellationToken, Task> write, CancellationToken token, Activity? activity, bool cleanup = false)
    {
        activity?.SetTag("journal.stage", operation);
        if (attemptId is not null)
        {
            activity?.SetTag("attempt.id", attemptId);
        }

        try
        {
            token.ThrowIfCancellationRequested();
            await write(token).ConfigureAwait(false);

            // Do not reinterpret cleanup expiry as tool cancellation, even if a writer ignored its token.
            if (operation != "CheckpointInvocation")
            {
                token.ThrowIfCancellationRequested();
            }
        }
        catch (Exception error)
        {
            activity?.SetTag("journal.outcome", "failed");
            activity?.SetStatus(ActivityStatusCode.Error);
            if (error is ArgumentException or JournalInvalidTransitionException)
            {
                throw;
            }

            throw JournalFailure(context, operation, cleanup && token.IsCancellationRequested ? "CleanupTimeout" : "Write", attemptId, outcome, result,
                executionError ?? (!cleanup && token.IsCancellationRequested ? error as OperationCanceledException : null), error);
        }
    }

    /// <summary>
    /// Creates a journal failure that retains authoritative durable evidence and any observed tool outcome.
    /// </summary>
    private static ToolExecutionJournalException JournalFailure(IToolExecutionContext context, string operation,
        string stage, Guid? attemptId, ToolInvocationOutcome? outcome, FunctionResultContent? result,
        Exception? executionError, Exception error)
    {
        // Preserve SQLite's authoritative revision when a minimal capture-error observation committed.
        ToolExecutionJournalException? journal = error as ToolExecutionJournalException;
        return new ToolExecutionJournalException(context.Identity, journal?.AttemptId ?? attemptId, journal?.Operation ?? operation,
            journal?.Stage ?? stage, journal?.JournalError ?? error,
            journal?.InvocationMayHaveStarted == true || outcome?.InvocationStartedAt is not null,
            executionError ?? journal?.ExecutionError, journal?.Observation ?? outcome, result ?? journal?.Result, journal?.DurableTurn);
    }

    /// <summary>
    /// Records cancellation before function entry when journaled, then throws the cancellation exception.
    /// </summary>
    private async Task CheckCancellationBeforeEntryAsync(IToolExecutionContext? context, ToolInvocationCheckpoint? checkpoint,
        CancellationToken requestToken, Activity? activity)
    {
        if (!requestToken.IsCancellationRequested)
        {
            return;
        }

        activity?.SetTag("tool.outcome", "cancelled_before_dispatch");
        OperationCanceledException cancelled = new(requestToken);
        if (context is not null)
        {
            ToolInvocationOutcome rejected = new(checkpoint!.AttemptId, ToolObservation.NotInvoked,
                NotInvokedReason.CancelledBeforeDispatch, null, this.timeProvider.GetUtcNow());
            await this.PersistCleanupAsync(context, "RecordOutcome", checkpoint.AttemptId, rejected, null, cancelled,
                token => context.RecordOutcomeAsync(rejected, null, token), activity).ConfigureAwait(false);
        }

        throw cancelled;
    }

    /// <summary>
    /// Persists cleanup evidence using the context's shared timeout budget.
    /// </summary>
    private async Task PersistCleanupAsync(IToolExecutionContext context, string operation, Guid? attemptId,
        ToolInvocationOutcome? outcome, FunctionResultContent? result, Exception? executionError,
        Func<CancellationToken, Task> write, Activity? activity)
    {
        CancellationToken token;
        try
        {
            token = context.GetCleanupToken(this.cleanupTimeout, this.timeProvider);
        }
        catch (Exception error)
        {
            activity?.SetTag("journal.stage", operation);
            activity?.SetTag("journal.outcome", "failed");
            activity?.SetStatus(ActivityStatusCode.Error);
            throw JournalFailure(context, operation, "CleanupBudget", attemptId, outcome, result, executionError, error);
        }

        await PersistAsync(context, operation, attemptId, outcome, result, executionError, write, token, activity, cleanup: true).ConfigureAwait(false);
    }
}
