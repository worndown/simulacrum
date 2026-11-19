namespace Simulacrum.AI.Execution
{
    public enum ExecutionPersistenceMode
    {
        Raw = 0,
        InMemory = 1,
        ConversationStore = 2
    }

    public enum ExecutionTurnStatus
    {
        Active = 0,
        Interrupted = 1,
        Completed = 2
    }

    public enum ToolObservation
    {
        NotInvoked = 0,
        Returned = 1,
        Threw = 2,
        Cancelled = 3,
        OutcomeUnknown = 4
    }

    public enum NotInvokedReason
    {
        MissingTool = 0,
        CancelledBeforeDispatch = 1,
        LocalPreflightFailed = 2
    }

    public enum TurnInterruptionReason
    {
        ModelFailure = 0,
        ToolCancellation = 1,
        RequestCancellation = 2,
        StreamFailure = 3,
        StreamDisposed = 4,
        RoundtripLimit = 5,
        OutstandingToolCalls = 6,
        ExplicitAbort = 7,
        Abandoned = 8,
        JournalFailure = 9,
        CommitFailure = 10,
    }

    /// <summary>
    /// Configuration captured and validated once at the start of an execution scope.
    /// </summary>
    public sealed record ToolExecutionJournalOptions
    {
        internal static string ProcessOwnerId { get; } = Guid.NewGuid().ToString("D");

        public bool Enabled { get; init; }
        public TimeSpan CleanupTimeout { get; init; } = TimeSpan.FromSeconds(5);
        public string? OwnerId { get; init; }

        internal string ResolveOwnerId()
        {
            this.Validate();
            return this.OwnerId ?? ProcessOwnerId;
        }

        internal void Validate()
        {
            // CancellationTokenSource timers support at most UInt32.MaxValue - 1 milliseconds.
            if (this.CleanupTimeout <= TimeSpan.Zero || this.CleanupTimeout.TotalMilliseconds > uint.MaxValue - 1)
            {
                throw new ArgumentOutOfRangeException(nameof(this.CleanupTimeout));
            }

            if (this.OwnerId is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(this.OwnerId);
            }
        }
    }

    /// <summary>
    /// A checkpoint permits entry; it does not prove that entry or an external effect occurred.
    /// </summary>
    internal enum ToolDispatchState
    {
        Checkpointed = 0,
        NotInvoked = 1
    }

    /// <summary>
    /// A logical exchange and its application execution instance. Owner IDs are not leases.
    /// </summary>
    internal sealed record JournaledTurnIdentity
    {
        public JournaledTurnIdentity(Guid turnId, Guid? conversationId, string ownerId)
        {
            if (turnId == Guid.Empty || conversationId == Guid.Empty)
            {
                throw new ArgumentException("Execution identifiers must not be empty.");
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
            this.TurnId = turnId;
            this.ConversationId = conversationId;
            this.OwnerId = ownerId;
        }

        public Guid TurnId { get; }
        public Guid? ConversationId { get; }
        public string OwnerId { get; }

        /// <summary>Allocates a new exchange; a null owner uses one ID for this process instance.</summary>
        public static JournaledTurnIdentity Create(Guid? conversationId = null, string? ownerId = null)
            => new(Guid.NewGuid(), conversationId, ownerId ?? ToolExecutionJournalOptions.ProcessOwnerId);
    }

    /// <summary>
    /// Positions in a completed model response, with duplicates retained in collection order.
    /// </summary>
    internal sealed record ToolCallPosition
    {
        public ToolCallPosition(int modelRequestIndex, int messageIndex, int contentIndex, int callOccurrenceIndex)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(modelRequestIndex);
            ArgumentOutOfRangeException.ThrowIfNegative(messageIndex);
            ArgumentOutOfRangeException.ThrowIfNegative(contentIndex);
            ArgumentOutOfRangeException.ThrowIfNegative(callOccurrenceIndex);
            this.ModelRequestIndex = modelRequestIndex;
            this.MessageIndex = messageIndex;
            this.ContentIndex = contentIndex;
            this.CallOccurrenceIndex = callOccurrenceIndex;
        }

        public int ModelRequestIndex { get; }
        public int MessageIndex { get; }
        public int ContentIndex { get; }
        public int CallOccurrenceIndex { get; }
    }
}
