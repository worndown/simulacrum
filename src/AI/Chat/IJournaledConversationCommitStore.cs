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
        IToolExecutionJournalStore JournalStore { get; }
        Task<JournaledConversationCommitResult> CommitCreateAsync(JournaledConversationCreate request, CancellationToken cancellationToken = default);
        Task<JournaledConversationCommitResult> CommitAppendAsync(JournaledConversationAppend request, CancellationToken cancellationToken = default);
    }

    /// <summary>New conversation ID must match Identity.ConversationId; the turn's base count is zero.</summary>
    internal sealed record JournaledConversationCreate(
        ConversationData Conversation, JournaledTurnIdentity Identity, long ExpectedJournalVersion, TurnTranscriptSnapshot FinalSnapshot);
    /// <summary>NewMessages must match the final current-turn snapshot; ExpectedNextOrderIndex matches its base count.</summary>
    internal sealed record JournaledConversationAppend(
        Guid ConversationId, IReadOnlyList<ChatMessage> NewMessages, int ExpectedNextOrderIndex,
        JournaledTurnIdentity Identity, long ExpectedJournalVersion, TurnTranscriptSnapshot FinalSnapshot);
    /// <summary>Authoritative record returned only after both history and journal completion commit.</summary>
    internal sealed record JournaledConversationCommitResult(
        ExecutionTurnRecord CompletedTurn, Guid TurnId, Guid ConversationId, int CommittedMessageCount, DateTimeOffset UpdatedAt);

    internal static class JournaledConversationCapabilities
    {
        /// <summary>Fail before execution if atomic completion or the exact configured journal is unavailable.</summary>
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
