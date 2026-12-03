using Simulacrum.AI.Chat;

namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// Persistence row for a conversation's metadata. Maps to/from
/// <see cref="Simulacrum.AI.Chat.ConversationData"/> and <see cref="Simulacrum.AI.Chat.ConversationMetadata"/>.
/// </summary>
internal sealed class ConversationEntity
{
    /// <summary>
    /// Stable identifier (primary key).
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Title, or <c>null</c> until one is set (e.g. by auto-naming).
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Absolute path of the containing folder.
    /// </summary>
    public string Path { get; set; } = ConversationPath.Root;

    /// <summary>
    /// Creation timestamp (stored UTC).
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Last-modified timestamp and the optimistic-concurrency token for metadata mutations. Every
    /// successful write advances it to a strictly greater value.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>
    /// Favorite flag.
    /// </summary>
    public bool IsFavorite { get; set; }

    /// <summary>
    /// Archived flag.
    /// </summary>
    public bool IsArchived { get; set; }

    /// <summary>
    /// Ordered messages belonging to this conversation.
    /// </summary>
    public List<MessageEntity> Messages { get; } = [];
}
