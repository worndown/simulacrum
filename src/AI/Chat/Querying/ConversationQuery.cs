namespace Simulacrum.AI.Chat.Querying
{
    /// <summary>
    /// Offset/limit query for listing and searching conversations.
    /// </summary>
    public record ConversationQuery
    {
        /// <summary>
        /// Containing folder to select. <c>null</c> (default) queries all folders; a specified
        /// value must be an absolute canonical <see cref="ConversationPath"/>.
        /// </summary>
        public string? Path { get; init; }

        /// <summary>
        /// Includes conversations in descendant folders when <see cref="Path"/> is specified.
        /// Default <c>false</c> selects only direct conversations. Ignored when path is null.
        /// </summary>
        public bool IncludeDescendants { get; init; } = false;

        /// <summary>
        /// Number of rows to skip (0-based). Default <c>0</c>.
        /// </summary>
        public int Offset { get; init; } = 0;

        /// <summary>
        /// Maximum number of rows to return. Default <c>50</c>.
        /// </summary>
        public int Limit { get; init; } = 50;

        /// <summary>
        /// Field to order by. Default <see cref="ConversationSortField.UpdatedAt"/>.
        /// </summary>
        public ConversationSortField SortBy { get; init; } = ConversationSortField.UpdatedAt;

        /// <summary>
        /// Sort direction. Default <see cref="SortDirection.Descending"/>.
        /// </summary>
        public SortDirection Direction { get; init; } = SortDirection.Descending;

        /// <summary>
        /// Flag-based filter to apply. Default <see cref="ConversationFilter.Active"/>.
        /// </summary>
        public ConversationFilter Filter { get; init; } = ConversationFilter.Active;
    }
}
