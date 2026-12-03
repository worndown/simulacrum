using Microsoft.Extensions.AI;
using Simulacrum.AI.Execution;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Optional capability for one atomic history/journal transaction in the same backend. It extends
    /// neither store port. Validate the active owner/version, conversation identity/base message count,
    /// final snapshot and every call/result before writing. No transaction spans model/tool awaits.
    /// Append retains message-count concurrency and missing-conversation errors from IConversationStore.
    /// </summary>
    internal interface IJournaledConversationCommitStore
    {
        /// <summary>
        /// Gets the journal store that participates in the same atomic transaction as conversation history.
        /// </summary>
        IToolExecutionJournalStore JournalStore { get; }

        /// <summary>
        /// Atomically creates a conversation with the completed turn's messages and marks its journal record complete.
        /// </summary>
        Task<JournaledConversationCommitResult> CommitCreateAsync(JournaledConversationCreate request, CancellationToken cancellationToken = default);

        /// <summary>
        /// Atomically appends the completed turn's messages and marks its journal record complete after validating concurrency.
        /// </summary>
        Task<JournaledConversationCommitResult> CommitAppendAsync(JournaledConversationAppend request, CancellationToken cancellationToken = default);
    }

    /// <summary>New conversation ID must match Identity.ConversationId; the turn's base count is zero.</summary>
    /// <param name="Conversation">The new conversation and its completed current-turn messages.</param>
    /// <param name="Identity">The journal turn, conversation and owner identifiers.</param>
    /// <param name="ExpectedJournalVersion">The journal version required for the commit.</param>
    /// <param name="FinalSnapshot">The final transcript snapshot to commit with history.</param>
    internal sealed record JournaledConversationCreate(
        ConversationData Conversation, JournaledTurnIdentity Identity, long ExpectedJournalVersion, TurnTranscriptSnapshot FinalSnapshot);

    /// <summary>
    /// NewMessages must match the final current-turn snapshot; ExpectedNextOrderIndex matches its base count.
    /// </summary>
    /// <param name="ConversationId">The existing conversation to append to.</param>
    /// <param name="NewMessages">The completed current-turn messages to append.</param>
    /// <param name="ExpectedNextOrderIndex">The message count loaded before the turn began.</param>
    /// <param name="Identity">The journal turn, conversation and owner identifiers.</param>
    /// <param name="ExpectedJournalVersion">The journal version required for the commit.</param>
    /// <param name="FinalSnapshot">The final transcript snapshot to commit with history.</param>
    internal sealed record JournaledConversationAppend(
        Guid ConversationId, IReadOnlyList<ChatMessage> NewMessages, int ExpectedNextOrderIndex,
        JournaledTurnIdentity Identity, long ExpectedJournalVersion, TurnTranscriptSnapshot FinalSnapshot);

    /// <summary>
    /// Authoritative record returned only after both history and journal completion commit.
    /// </summary>
    /// <param name="CompletedTurn">The authoritative completed journal record.</param>
    /// <param name="TurnId">The identifier of the committed turn.</param>
    /// <param name="ConversationId">The identifier of the conversation containing the committed messages.</param>
    /// <param name="CommittedMessageCount">The conversation's total message count after commit.</param>
    /// <param name="UpdatedAt">The conversation's last-modified timestamp after commit.</param>
    internal sealed record JournaledConversationCommitResult(
        ExecutionTurnRecord CompletedTurn, Guid TurnId, Guid ConversationId, int CommittedMessageCount, DateTimeOffset UpdatedAt);

    /// <summary>
    /// Validates conversation-store support for atomic history and journal completion.
    /// </summary>
    internal static class JournaledConversationCapabilities
    {
        /// <summary>
        /// Fail before execution if atomic completion or the exact configured journal is unavailable.
        /// </summary>
        public static IJournaledConversationCommitStore RequireAtomicCommit(
            IConversationStore store, IToolExecutionJournalStore? configuredJournal = null)
        {
            ArgumentNullException.ThrowIfNull(store);
            if (store is not IJournaledConversationCommitStore capability || capability.JournalStore is null)
            {
                throw new NotSupportedException("The conversation store does not support atomic journaled completion.");
            }

            if (configuredJournal is not null && !ReferenceEquals(configuredJournal, capability.JournalStore))
            {
                throw new ArgumentException("The configured journal must be the atomic capability's exact journal instance.", nameof(configuredJournal));
            }

            return capability;
        }
    }
}
