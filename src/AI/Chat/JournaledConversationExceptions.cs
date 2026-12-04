using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat;

/// <summary>
/// Indicates that a journaled exchange is incomplete and cannot be committed to conversation history.
/// </summary>
public sealed class JournaledTurnIncompleteException : InvalidOperationException
{
    /// <summary>
    /// Creates an exception with the turn identity, interruption reason and captured model responses.
    /// </summary>
    public JournaledTurnIncompleteException(Guid turnId, TurnInterruptionReason reason, IReadOnlyList<ChatResponse> responses)
        : base("The journaled exchange is incomplete.")
    {
        this.TurnId = turnId;
        this.Reason = reason;
        this.Responses = responses;
    }

    /// <summary>
    /// Gets the identifier of the incomplete turn.
    /// </summary>
    public Guid TurnId { get; }

    /// <summary>
    /// Gets the reason the exchange is incomplete.
    /// </summary>
    public TurnInterruptionReason Reason { get; }

    /// <summary>
    /// Gets the responses captured before the exchange was found to be incomplete.
    /// </summary>
    public IReadOnlyList<ChatResponse> Responses { get; }
}

/// <summary>
/// Commit acknowledgement failure. Resolve durability by read only; never replay tools or blindly retry history.
/// </summary>
public sealed class JournaledConversationCommitException : Exception
{
    /// <summary>
    /// Creates an exception identifying the failed commit and whether it may already be durable.
    /// </summary>
    public JournaledConversationCommitException(Guid turnId, Guid conversationId, bool commitMayHaveSucceeded, Exception error)
        : base("Journaled conversation commit could not be confirmed.", error)
    {
        this.TurnId = turnId;
        this.ConversationId = conversationId;
        this.CommitMayHaveSucceeded = commitMayHaveSucceeded;
    }

    /// <summary>
    /// Gets the identifier of the turn whose commit could not be confirmed.
    /// </summary>
    public Guid TurnId { get; }

    /// <summary>
    /// Gets the identifier of the conversation involved in the commit.
    /// </summary>
    public Guid ConversationId { get; }

    /// <summary>
    /// Gets whether the commit may have succeeded and requires inspection of stored evidence.
    /// </summary>
    public bool CommitMayHaveSucceeded { get; }
}

/// <summary>
/// Ancillary failure after confirmed history/journal completion, distinct from an interrupted exchange.
/// </summary>
public sealed class JournaledConversationPostCommitException : Exception
{
    /// <summary>
    /// Creates an exception for ancillary work that failed after history and journal completion were confirmed.
    /// </summary>
    public JournaledConversationPostCommitException(Guid turnId, Guid conversationId, IReadOnlyList<ChatResponse> responses, Exception error)
        : base("The conversation committed, but post-commit work failed.", error)
    {
        this.TurnId = turnId;
        this.ConversationId = conversationId;
        this.Responses = responses;
    }

    /// <summary>
    /// Gets <c>true</c>, indicating that conversation history was committed despite the ancillary failure.
    /// </summary>
    public bool HistoryCommitted => true;

    /// <summary>
    /// Gets the identifier of the successfully committed turn.
    /// </summary>
    public Guid TurnId { get; }

    /// <summary>
    /// Gets the identifier of the conversation containing the committed messages.
    /// </summary>
    public Guid ConversationId { get; }

    /// <summary>
    /// Gets the model responses produced by the committed turn.
    /// </summary>
    public IReadOnlyList<ChatResponse> Responses { get; }
}