using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

/// <summary>
/// Indicates that a journal operation used an execution owner or revision that no longer matches the stored turn.
/// </summary>
public sealed class JournalConcurrencyConflictException : Exception
{
    /// <summary>
    /// Initializes a concurrency conflict with the affected turn and error message.
    /// </summary>
    public JournalConcurrencyConflictException(Guid turnId, string message) : base(message) => this.TurnId = turnId;

    /// <summary>
    /// Gets the identifier of the turn whose ownership or revision did not match.
    /// </summary>
    public Guid TurnId { get; }
}

/// <summary>
/// Required persistence/capture failure, separate from ordinary tool errors. Default text contains
/// no payloads. DurableTurn is present only when a minimal capture-error observation was committed;
/// the scope can adopt its version for cleanup but must still latch failure. No automatic retry.
/// </summary>
public sealed class ToolExecutionJournalException : Exception
{
    internal ToolExecutionJournalException(
        JournaledTurnIdentity identity, Guid? attemptId, string operation, string stage, Exception journalError,
        bool invocationMayHaveStarted, Exception? executionError = null,
        ToolInvocationOutcome? observation = null, FunctionResultContent? result = null,
        ExecutionTurnRecord? durableTurn = null)
        : base("Required tool-execution evidence could not be persisted.", journalError)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(journalError);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        if (attemptId == Guid.Empty) { throw new ArgumentException("Attempt ID must not be empty.", nameof(attemptId)); }
        this.Identity = identity;
        this.AttemptId = attemptId;
        this.Operation = operation;
        this.Stage = stage;
        this.JournalError = journalError;
        this.InvocationMayHaveStarted = invocationMayHaveStarted;
        this.ExecutionError = executionError;
        this.Observation = observation;
        this.Result = result;
        this.DurableTurn = durableTurn;
    }

    internal JournaledTurnIdentity Identity { get; }

    /// <summary>
    /// Gets the identifier of the turn whose evidence could not be persisted.
    /// </summary>
    public Guid TurnId => this.Identity.TurnId;

    /// <summary>
    /// Gets the associated conversation identifier, when available.
    /// </summary>
    public Guid? ConversationId => this.Identity.ConversationId;

    /// <summary>
    /// Gets the execution owner identifier captured for the turn.
    /// </summary>
    public string OwnerId => this.Identity.OwnerId;

    /// <summary>
    /// Gets the affected tool attempt identifier, when the failure concerns an attempt.
    /// </summary>
    public Guid? AttemptId { get; }

    /// <summary>
    /// Gets the journal operation that failed.
    /// </summary>
    public string Operation { get; }

    /// <summary>
    /// Gets the persistence or capture stage at which the failure occurred.
    /// </summary>
    public string Stage { get; }

    /// <summary>
    /// Gets the underlying journal persistence or capture error.
    /// </summary>
    public Exception JournalError { get; }

    /// <summary>
    /// Gets the tool or execution error that accompanied the journal failure, when available.
    /// </summary>
    public Exception? ExecutionError { get; }
    internal ToolInvocationOutcome? Observation { get; }

    /// <summary>
    /// Gets the tool outcome observed before the journal failure, when available.
    /// </summary>
    public ToolObservation? ObservedOutcome => this.Observation?.Observation;

    /// <summary>
    /// Gets the function result produced before the journal failure, when available.
    /// </summary>
    public FunctionResultContent? Result { get; }
    internal ExecutionTurnRecord? DurableTurn { get; }

    /// <summary>
    /// Gets whether a minimal capture-error observation was committed despite the failure.
    /// </summary>
    public bool EvidencePersisted => this.DurableTurn is not null;

    /// <summary>
    /// Gets whether tool invocation may have begun before the failure.
    /// </summary>
    public bool InvocationMayHaveStarted { get; }

    /// <summary>
    /// Returns the exception type and message without including underlying diagnostics or application payloads.
    /// </summary>
    // Inner diagnostics remain explicitly inspectable, but may themselves contain application payloads.
    public override string ToString() => $"{this.GetType().FullName}: {this.Message}";
}

internal sealed class JournalInvalidTransitionException : InvalidOperationException
{
    /// <summary>
    /// Initializes an invalid transition error with the affected turn and error message.
    /// </summary>
    public JournalInvalidTransitionException(Guid turnId, string message) : base(message) => this.TurnId = turnId;

    /// <summary>
    /// Gets the identifier of the turn whose requested transition was invalid.
    /// </summary>
    public Guid TurnId { get; }
}
