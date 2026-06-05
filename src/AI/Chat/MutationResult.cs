namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Outcome of a convenience mutation that resolves optimistic concurrency internally
    /// (see <see cref="ConversationStoreExtensions"/>). These helpers translate the token-based
    /// exceptions of <see cref="IConversationStore"/> into a value so callers need not catch them.
    /// </summary>
    public enum MutationResult
    {
        /// <summary>The mutation was applied.</summary>
        Ok,

        /// <summary>
        /// The conversation did not exist, or was deleted before the write could land — i.e. the
        /// underlying call would have thrown <see cref="KeyNotFoundException"/>.
        /// </summary>
        NotFound,

        /// <summary>
        /// The mutation kept losing to concurrent writers and was abandoned after exhausting the retry
        /// budget — i.e. a <see cref="ConcurrencyConflictException"/> persisted across the retries.
        /// </summary>
        Conflict,
    }
}