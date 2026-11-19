using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution
{
    public sealed class JournalConcurrencyConflictException : Exception
    {
        public JournalConcurrencyConflictException(Guid turnId, string message) : base(message) => this.TurnId = turnId;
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
        public Guid TurnId => this.Identity.TurnId;
        public Guid? ConversationId => this.Identity.ConversationId;
        public string OwnerId => this.Identity.OwnerId;
        public Guid? AttemptId { get; }
        public string Operation { get; }
        public string Stage { get; }
        public Exception JournalError { get; }
        public Exception? ExecutionError { get; }
        internal ToolInvocationOutcome? Observation { get; }
        public ToolObservation? ObservedOutcome => this.Observation?.Observation;
        public FunctionResultContent? Result { get; }
        internal ExecutionTurnRecord? DurableTurn { get; }
        public bool EvidencePersisted => this.DurableTurn is not null;
        public bool InvocationMayHaveStarted { get; }

        // Inner diagnostics remain explicitly inspectable, but may themselves contain application payloads.
        public override string ToString() => $"{this.GetType().FullName}: {this.Message}";
    }

    internal sealed class JournalInvalidTransitionException : InvalidOperationException
    {
        public JournalInvalidTransitionException(Guid turnId, string message) : base(message) => this.TurnId = turnId;
        public Guid TurnId { get; }
    }
}
