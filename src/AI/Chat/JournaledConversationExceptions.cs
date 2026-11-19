using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat
{
    public sealed class JournaledTurnIncompleteException : InvalidOperationException
    {
        public JournaledTurnIncompleteException(Guid turnId, TurnInterruptionReason reason, IReadOnlyList<ChatResponse> responses)
            : base("The journaled exchange is incomplete.")
        {
            this.TurnId = turnId;
            this.Reason = reason;
            this.Responses = responses;
        }

        public Guid TurnId { get; }
        public TurnInterruptionReason Reason { get; }
        public IReadOnlyList<ChatResponse> Responses { get; }
    }

    /// <summary>Commit acknowledgement failure. Resolve durability by read only; never replay tools or blindly retry history.</summary>
    public sealed class JournaledConversationCommitException : Exception
    {
        public JournaledConversationCommitException(Guid turnId, Guid conversationId, bool commitMayHaveSucceeded, Exception error)
            : base("Journaled conversation commit could not be confirmed.", error)
        {
            this.TurnId = turnId;
            this.ConversationId = conversationId;
            this.CommitMayHaveSucceeded = commitMayHaveSucceeded;
        }

        public Guid TurnId { get; }
        public Guid ConversationId { get; }
        public bool CommitMayHaveSucceeded { get; }
    }

    /// <summary>Ancillary failure after confirmed history/journal completion, distinct from an interrupted exchange.</summary>
    public sealed class JournaledConversationPostCommitException : Exception
    {
        public JournaledConversationPostCommitException(Guid turnId, Guid conversationId, IReadOnlyList<ChatResponse> responses, Exception error)
            : base("The conversation committed, but post-commit work failed.", error)
        {
            this.TurnId = turnId;
            this.ConversationId = conversationId;
            this.Responses = responses;
        }

        public bool HistoryCommitted => true;
        public Guid TurnId { get; }
        public Guid ConversationId { get; }
        public IReadOnlyList<ChatResponse> Responses { get; }
    }
}
