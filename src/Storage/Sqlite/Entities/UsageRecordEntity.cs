namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// Append-only persistence row for per–model-call token usage. Maps to/from
/// <see cref="Simulacrum.AI.Chat.UsageRecord"/>. <see cref="ConversationId"/> is informational and is
/// <em>not</em> a foreign key — usage rows survive conversation deletion.
/// </summary>
internal sealed class UsageRecordEntity
{
    /// <summary>
    /// Primary key.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Conversation the call belonged to (informational; not an FK).
    /// </summary>
    public Guid ConversationId { get; set; }

    /// <summary>
    /// Groups all rows produced by a single turn invocation.
    /// </summary>
    public Guid TurnId { get; set; }

    /// <summary>
    /// Assistant message produced by this call (informational; nullable).
    /// </summary>
    public Guid? MessageId { get; set; }

    /// <summary>
    /// Provider name (OpenAI, Azure, Anthropic, Google, DeepSeek).
    /// </summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>
    /// Model developer, independently of the hosting service.
    /// </summary>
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
    /// When the completion occurred (stored UTC).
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
