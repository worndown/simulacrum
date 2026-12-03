namespace Simulacrum.AI.Storage.Sqlite.Entities;

/// <summary>
/// Persistence row for one <c>Microsoft.Extensions.AI.AIContent</c> part of a message. The part is stored
/// as JSON (<see cref="Json"/>); <see cref="Text"/> holds the extracted plain text for text-bearing parts
/// and feeds the full-text index.
/// </summary>
internal sealed class ContentPartEntity
{
    /// <summary>
    /// Primary key.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Owning message (foreign key).
    /// </summary>
    public Guid MessageId { get; set; }

    /// <summary>
    /// 0-based position within the message; defines content-part order.
    /// </summary>
    public int OrderIndex { get; set; }

    /// <summary>
    /// Discriminator for the part's CLR type (informational), e.g. <c>TextContent</c>, <c>FunctionCallContent</c>.
    /// </summary>
    public string ContentType { get; set; } = string.Empty;

    /// <summary>
    /// The part serialized via <c>AIJsonUtilities.DefaultOptions</c>.
    /// </summary>
    public string Json { get; set; } = string.Empty;

    /// <summary>
    /// Extracted plain text for text-bearing parts (drives full-text search); <c>null</c> otherwise.
    /// </summary>
    public string? Text { get; set; }

    /// <summary>
    /// Owning message navigation.
    /// </summary>
    public MessageEntity? Message { get; set; }
}
