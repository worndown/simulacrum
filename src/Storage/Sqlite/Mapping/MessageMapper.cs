using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Storage.Sqlite.Entities;

namespace Simulacrum.AI.Storage.Sqlite.Mapping;

/// <summary>
/// Translates <see cref="ChatMessage"/> to/from its persistence rows (<see cref="MessageEntity"/> plus
/// ordered <see cref="ContentPartEntity"/> children). Each content part is serialized with
/// <see cref="AIJsonUtilities.DefaultOptions"/> so the polymorphic <see cref="AIContent"/> graph
/// round-trips. <see cref="ChatMessage.RawRepresentation"/> is provider-runtime state and is not persisted.
/// </summary>
internal static class MessageMapper
{
    private static readonly JsonSerializerOptions JsonOptions = AIJsonUtilities.DefaultOptions;

    /// <summary>
    /// Builds the persistence rows for <paramref name="message"/> at the given position. The message's
    /// <c>MessageId</c> is used as the row key when it is a valid <see cref="Guid"/>; otherwise a fresh one
    /// is assigned.
    /// </summary>
    public static MessageEntity ToEntity(ChatMessage message, Guid conversationId, int orderIndex, DateTimeOffset createdAt)
    {
        Guid id = Guid.TryParse(message.MessageId, out Guid parsed) ? parsed : Guid.NewGuid();

        MessageEntity entity = new()
        {
            Id = id,
            ConversationId = conversationId,
            OrderIndex = orderIndex,
            Role = message.Role.Value,
            AuthorName = message.AuthorName,
            AdditionalPropertiesJson = SerializeAdditionalProperties(message.AdditionalProperties),
            CreatedAt = createdAt,
        };

        int partIndex = 0;
        foreach (AIContent part in message.Contents)
        {
            entity.Contents.Add(new ContentPartEntity
            {
                Id = Guid.NewGuid(),
                MessageId = id,
                OrderIndex = partIndex++,
                ContentType = part.GetType().Name,
                Json = JsonSerializer.Serialize(part, JsonOptions),
                Text = ExtractText(part),
            });
        }

        return entity;
    }

    /// <summary>
    /// Reconstructs a <see cref="ChatMessage"/> from a loaded entity and its (already ordered) content parts.
    /// </summary>
    public static ChatMessage ToChatMessage(MessageEntity entity)
    {
        List<AIContent> contents = new(entity.Contents.Count);
        foreach (ContentPartEntity part in entity.Contents.OrderBy(p => p.OrderIndex))
        {
            AIContent? content = JsonSerializer.Deserialize<AIContent>(part.Json, JsonOptions);
            if (content is not null)
            {
                contents.Add(content);
            }
        }

        ChatMessage message = new(new ChatRole(entity.Role), contents)
        {
            MessageId = entity.Id.ToString(),
            AuthorName = entity.AuthorName,
        };

        if (entity.AdditionalPropertiesJson is not null)
        {
            message.AdditionalProperties = JsonSerializer.Deserialize<AdditionalPropertiesDictionary>(
                entity.AdditionalPropertiesJson, JsonOptions);
        }

        return message;
    }

    /// <summary>
    /// Plain text of a text-bearing part (drives full-text search), or <c>null</c>.
    /// </summary>
    private static string? ExtractText(AIContent part)
        => part is TextContent { Text.Length: > 0 } text ? text.Text : null;

    /// <summary>
    /// Serializes nonempty message properties as JSON, or returns <c>null</c> when absent or empty.
    /// </summary>
    private static string? SerializeAdditionalProperties(AdditionalPropertiesDictionary? properties)
        => properties is { Count: > 0 } ? JsonSerializer.Serialize(properties, JsonOptions) : null;
}
