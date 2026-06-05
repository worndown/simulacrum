namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Raised when a conversation is auto-named so the UI can refresh its title.
    /// </summary>
    public sealed class ConversationRenamedEventArgs : EventArgs
    {
        /// <summary>
        /// Creates the event args for the renamed conversation and its new name.
        /// </summary>
        public ConversationRenamedEventArgs(Guid conversationId, string name)
        {
            this.ConversationId = conversationId;
            this.Name = name;
        }

        /// <summary>
        /// The conversation that was renamed.
        /// </summary>
        public Guid ConversationId { get; }

        /// <summary>
        /// The newly assigned name.
        /// </summary>
        public string Name { get; }
    }
}