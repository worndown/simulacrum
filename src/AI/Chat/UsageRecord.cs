namespace Simulacrum.AI.Chat
{
    /// <summary>
    /// Per–model-call token usage carried across the persistence port. One instance per
    /// <c>IChatClient.GetResponseAsync</c> call. Plain DTO with no persistence dependency:
    /// <see cref="ConversationId"/> and <see cref="MessageId"/> are informational only. The store maps
    /// this to/from its own append-only usage row.
    /// </summary>
    public record UsageRecord
    {
        /// <summary>
        /// Primary key. Assigned by the store when left <see cref="Guid.Empty"/>.
        /// </summary>
        public Guid Id { get; set; }

        /// <summary>
        /// Conversation ID (informational).
        /// </summary>
        public Guid ConversationId { get; set; }

        /// <summary>
        /// Identifies all rows produced by a single turn invocation. Summarization calls use their
        /// own <see cref="TurnId"/>.
        /// </summary>
        public Guid TurnId { get; set; }

        /// <summary>
        /// The assistant message ID produced by this model call (informational; nullable for
        /// summarization rows or when no message was produced).
        /// </summary>
        public Guid? MessageId { get; set; }

        /// <summary>
        /// Provider name (OpenAI, Azure, Anthropic, Google, DeepSeek).
        /// </summary>
        public string Provider { get; set; } = string.Empty;

        /// <summary>The model's developer, independently of its hosting service.</summary>
        public string Publisher { get; set; } = ModelPublishers.Unknown;

        /// <summary>
        /// Model identifier.
        /// </summary>
        public string ModelId { get; set; } = string.Empty;

        /// <summary>
        /// Model display name.
        /// </summary>
        public string ModelName { get; set; } = string.Empty;

        /// <summary>
        /// When the completion occurred. Assigned by the store when left at its default.
        /// </summary>
        public DateTimeOffset Timestamp { get; set; }

        /// <summary>
        /// Input/prompt tokens consumed.
        /// </summary>
        public int? InputTokens { get; set; }

        /// <summary>
        /// Output/completion tokens generated.
        /// </summary>
        public int? OutputTokens { get; set; }

        /// <summary>
        /// Cached input tokens (prompt cache hits).
        /// </summary>
        public int? CachedInputTokens { get; set; }

        /// <summary>
        /// Reasoning/thinking tokens used.
        /// </summary>
        public int? ReasoningTokens { get; set; }
    }
}