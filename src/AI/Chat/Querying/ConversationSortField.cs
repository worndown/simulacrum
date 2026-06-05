namespace Simulacrum.AI.Chat.Querying
{
    /// <summary>
    /// Field a conversation listing is ordered by.
    /// </summary>
    public enum ConversationSortField
    {
        /// <summary>
        /// Order by creation timestamp.
        /// </summary>
        CreatedAt,

        /// <summary>
        /// Order by last-modified timestamp (the default).
        /// </summary>
        UpdatedAt,

        /// <summary>
        /// Order by title.
        /// </summary>
        Name,
    }
}