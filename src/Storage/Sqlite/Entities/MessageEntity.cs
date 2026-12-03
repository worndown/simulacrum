namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// Persistence row for a single message in a conversation. The polymorphic content lives in the child
/// <see cref="ContentPartEntity"/> rows; this row carries the message-level fields of
/// <c>Microsoft.Extensions.AI.ChatMessage</c>.
/// </summary>
internal sealed class MessageEntity
{
    /// <summary>
    /// Primary key — the message's <c>ChatMessage.MessageId</c> as a <see cref="Guid"/>.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Owning conversation (foreign key).
    /// </summary>
    public Guid ConversationId { get; set; }

    /// <summary>
    /// 0-based position within the conversation; defines message order and the append token.
    /// </summary>
    public int OrderIndex { get; set; }

    /// <summary>
    /// The chat role (<c>ChatRole.Value</c>): <c>user</c>, <c>assistant</c>, <c>tool</c>, <c>system</c>.
    /// </summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>
    /// Optional author name (<c>ChatMessage.AuthorName</c>).
    /// </summary>
    public string? AuthorName { get; set; }

    /// <summary>
    /// Serialized <c>ChatMessage.AdditionalProperties</c>, or <c>null</c> when absent.
    /// </summary>
    public string? AdditionalPropertiesJson { get; set; }

    /// <summary>
    /// When the row was persisted (stored UTC).
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Owning conversation navigation.
    /// </summary>
    public ConversationEntity? Conversation { get; set; }

    /// <summary>
    /// Ordered content parts of this message.
    /// </summary>
    public List<ContentPartEntity> Contents { get; } = [];
}
