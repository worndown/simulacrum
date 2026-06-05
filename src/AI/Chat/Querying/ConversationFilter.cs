namespace Simulacrum.AI.Chat.Querying
{
    /// <summary>
    /// Flag-based filter for a conversation listing.
    /// </summary>
    public enum ConversationFilter
    {
        /// <summary>
        /// Not archived.
        /// </summary>
        Active,

        /// <summary>
        /// Flagged as favorite.
        /// </summary>
        Favorites,

        /// <summary>
        /// Archived.
        /// </summary>
        Archived,

        /// <summary>
        /// No filter.
        /// </summary>
        All,
    }
}