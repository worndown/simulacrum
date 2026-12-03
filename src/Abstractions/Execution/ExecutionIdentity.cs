namespace Simulacrum.AI.Execution;

/// <summary>
/// Identifies how an execution scope stores conversation history alongside its journal evidence.
/// </summary>
public enum ExecutionPersistenceMode
{
    /// <summary>
    /// The application manages model requests and history directly.
    /// </summary>
    Raw = 0,
    /// <summary>
    /// Conversation history is maintained in memory.
    /// </summary>
    InMemory = 1,
    /// <summary>
    /// Conversation history is persisted through a store with atomic journal completion.
    /// </summary>
    ConversationStore = 2
}

/// <summary>
/// Describes the lifecycle of a journaled execution turn.
/// </summary>
public enum ExecutionTurnStatus
{
    /// <summary>
    /// The turn is open for execution evidence updates.
    /// </summary>
    Active = 0,
    /// <summary>
    /// The turn ended before successful completion and cannot resume.
    /// </summary>
    Interrupted = 1,
    /// <summary>
    /// The turn ended with a successful final response and no unresolved calls.
    /// </summary>
    Completed = 2
}

/// <summary>
/// Describes an observed tool invocation outcome without guaranteeing external effects.
/// </summary>
public enum ToolObservation
{
    /// <summary>
    /// The tool was not entered.
    /// </summary>
    NotInvoked = 0,

    /// <summary>
    /// The tool returned a result.
    /// </summary>
    Returned = 1,

    /// <summary>
    /// The tool threw an exception after entry.
    /// </summary>
    Threw = 2,

    /// <summary>
    /// Cancellation was observed after tool entry.
    /// </summary>
    Cancelled = 3,

    /// <summary>
    /// No terminal outcome was recorded for a checkpointed attempt.
    /// </summary>
    OutcomeUnknown = 4
}

/// <summary>
/// Describes why a requested tool was not entered.
/// </summary>
public enum NotInvokedReason
{
    /// <summary>
    /// No matching tool was available.
    /// </summary>
    MissingTool = 0,

    /// <summary>
    /// Cancellation was confirmed before tool entry.
    /// </summary>
    CancelledBeforeDispatch = 1,

    /// <summary>
    /// Local validation or preparation failed before tool entry.
    /// </summary>
    LocalPreflightFailed = 2
}

/// <summary>
/// Describes the first recorded cause of an execution turn's interruption.
/// </summary>
public enum TurnInterruptionReason
{
    /// <summary>
    /// A model request failed.
    /// </summary>
    ModelFailure = 0,
    /// <summary>
    /// Cancellation was observed during tool execution.
    /// </summary>
    ToolCancellation = 1,
    /// <summary>
    /// The execution request was cancelled.
    /// </summary>
    RequestCancellation = 2,
    /// <summary>
    /// A streaming response failed.
    /// </summary>
    StreamFailure = 3,
    /// <summary>
    /// A streaming response was disposed before completion.
    /// </summary>
    StreamDisposed = 4,
    /// <summary>
    /// The configured model roundtrip limit was reached.
    /// </summary>
    RoundtripLimit = 5,
    /// <summary>
    /// The exchange ended with unresolved tool calls.
    /// </summary>
    OutstandingToolCalls = 6,
    /// <summary>
    /// The application explicitly aborted the turn.
    /// </summary>
    ExplicitAbort = 7,
    /// <summary>
    /// An execution scope or model capture was disposed without completion.
    /// </summary>
    Abandoned = 8,
    /// <summary>
    /// Required journal evidence could not be persisted or captured.
    /// </summary>
    JournalFailure = 9,
    /// <summary>
    /// The conversation history and journal completion commit failed.
    /// </summary>
    CommitFailure = 10,
}

/// <summary>
/// Configuration captured and validated once at the start of an execution scope.
/// </summary>
public sealed record ToolExecutionJournalOptions
{
    internal static string ProcessOwnerId { get; } = Guid.NewGuid().ToString("D");

    /// <summary>
    /// Gets or sets whether conversation execution uses the tool execution journal.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Gets or sets the independent time budget for outcome and interruption cleanup after tool entry.
    /// </summary>
    public TimeSpan CleanupTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the execution owner identifier; null uses an identifier allocated for this process instance.
    /// </summary>
    public string? OwnerId { get; set; }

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
    /// <summary>
    /// Initializes a turn identity with a nonempty turn identifier, optional conversation identifier, and owner.
    /// </summary>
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

    /// <summary>
    /// Gets the identifier of the logical execution turn.
    /// </summary>
    public Guid TurnId { get; }

    /// <summary>
    /// Gets the associated conversation identifier, when available.
    /// </summary>
    public Guid? ConversationId { get; }

    /// <summary>
    /// Gets the application execution owner identifier, which is not a lease.
    /// </summary>
    public string OwnerId { get; }

    /// <summary>
    /// Allocates a new exchange; a null owner uses one ID for this process instance.
    /// </summary>
    public static JournaledTurnIdentity Create(Guid? conversationId = null, string? ownerId = null)
        => new(Guid.NewGuid(), conversationId, ownerId ?? ToolExecutionJournalOptions.ProcessOwnerId);
}

/// <summary>
/// Positions in a completed model response, with duplicates retained in collection order.
/// </summary>
internal sealed record ToolCallPosition
{
    /// <summary>
    /// Initializes a call position using nonnegative model request, message, content, and call occurrence indices.
    /// </summary>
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

    /// <summary>
    /// Gets the zero-based model request index within the turn.
    /// </summary>
    public int ModelRequestIndex { get; }

    /// <summary>
    /// Gets the zero-based message index within the model response.
    /// </summary>
    public int MessageIndex { get; }

    /// <summary>
    /// Gets the zero-based content index within the response message.
    /// </summary>
    public int ContentIndex { get; }

    /// <summary>
    /// Gets the zero-based call occurrence index within the model response, including duplicate calls.
    /// </summary>
    public int CallOccurrenceIndex { get; }
}
