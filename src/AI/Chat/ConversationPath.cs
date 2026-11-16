namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Provider-independent rules for absolute, case-sensitive conversation folder paths.
    /// Paths preserve spaces and Unicode exactly; validation never normalizes them.
    /// </summary>
    public static class ConversationPath
    {
        /// <summary>
        /// The root folder, and the default location for new conversations.
        /// </summary>
        public const string Root = "/";

        /// <summary>
        /// Requires an absolute canonical path. Except for root, paths have nonempty segments
        /// separated by single forward slashes, with no trailing slash or <c>.</c>/<c>..</c> segments.
        /// Backslashes and control characters are forbidden.
        /// </summary>
        /// <exception cref="ArgumentException">The path is not canonical.</exception>
        public static void Validate(string path)
        {
            ArgumentNullException.ThrowIfNull(path);

            if (!path.StartsWith('/') || path.Contains('\\') || path.Any(char.IsControl))
            {
                throw new ArgumentException("A conversation path must be absolute and contain no backslashes or control characters.", nameof(path));
            }

            if (path == Root)
            {
                return;
            }

            foreach (string segment in path[1..].Split('/'))
            {
                if (segment.Length == 0 || segment is "." or "..")
                {
                    throw new ArgumentException("A conversation path must contain nonempty segments, no trailing separator, and no '.' or '..' segments.", nameof(path));
                }
            }
        }
    }
}
