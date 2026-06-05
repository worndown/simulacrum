namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Thrown when an optimistic-concurrency check fails on a conversation mutation — the caller's
    /// expected token (<c>UpdatedAt</c> for metadata mutations, or the next order index for an append)
    /// did not match the current stored state, meaning another writer committed first.
    /// </summary>
    /// <remarks>
    /// This is an expected, recoverable outcome of concurrent edits, not a bug: the standard response is
    /// to re-read the conversation and retry with the fresh token, which is exactly what the
    /// <see cref="ConversationStoreExtensions"/> helpers do before surfacing
    /// <see cref="MutationResult.Conflict"/>. It is distinct from <see cref="KeyNotFoundException"/>,
    /// which the store throws when the conversation does not exist at all (rather than merely having
    /// moved on). See <see cref="IConversationStore"/> for the full concurrency contract.
    /// </remarks>
    public sealed class ConcurrencyConflictException : Exception
    {
        /// <summary>
        /// Creates the exception for the given conversation with an explanatory message.
        /// </summary>
        public ConcurrencyConflictException(Guid conversationId, string message)
            : base(message)
        {
            this.ConversationId = conversationId;
        }

        /// <summary>
        /// The conversation whose mutation conflicted.
        /// </summary>
        public Guid ConversationId { get; }
    }
}