using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// A fully loaded conversation: metadata plus its ordered messages.
    /// The service layer constructs the final <see cref="Conversation"/> domain object from this,
    /// supplying the caller's <c>IChatClient</c>.
    /// </summary>
    /// <param name="Id">Stable identifier.</param>
    /// <param name="Name">Title, or <c>null</c> until one is set (e.g. by auto-naming).</param>
    /// <param name="Path">Persisted absolute, case-sensitive path of the containing folder.</param>
    /// <param name="CreatedAt">Creation timestamp.</param>
    /// <param name="UpdatedAt">
    /// Last-modified timestamp, and the optimistic-concurrency token for metadata mutations
    /// (see <see cref="ConversationMetadata.UpdatedAt"/>).
    /// </param>
    /// <param name="IsFavorite">Favorite flag.</param>
    /// <param name="IsArchived">Archived flag.</param>
    /// <param name="Messages">
    /// The conversation's messages in order. Their count is the <c>expectedNextOrderIndex</c> to pass to
    /// <see cref="IConversationStore.AppendMessagesAsync"/> when appending onto this loaded view.
    /// </param>
    public sealed record ConversationData(
        Guid Id,
        string? Name,
        string Path,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt,
        bool IsFavorite,
        bool IsArchived,
        IReadOnlyList<ChatMessage> Messages);
}
