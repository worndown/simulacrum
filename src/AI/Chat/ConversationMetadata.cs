namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Conversation metadata without messages. Returned by listing/metadata reads.
    /// </summary>
    /// <param name="Id">Stable identifier.</param>
    /// <param name="Name">Title, or <c>null</c> until one is set (e.g. by auto-naming).</param>
    /// <param name="Path">Absolute, case-sensitive path of the containing folder.</param>
    /// <param name="CreatedAt">Creation timestamp.</param>
    /// <param name="UpdatedAt">
    /// Last-modified timestamp, and the optimistic-concurrency token: pass it back as
    /// <c>expectedUpdatedAt</c> to <see cref="IConversationStore.UpdateNameAsync"/>,
    /// <see cref="IConversationStore.UpdateFlagsAsync"/>, <see cref="IConversationStore.UpdatePathAsync"/>,
    /// or <see cref="IConversationStore.DeleteAsync"/>.
    /// Every successful mutation advances it, so a value is valid for exactly one write.
    /// </param>
    /// <param name="IsFavorite">Favorite flag.</param>
    /// <param name="IsArchived">Archived flag.</param>
    public sealed record ConversationMetadata(
        Guid Id,
        string? Name,
        string Path,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        bool IsFavorite,
        bool IsArchived);
}
