using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Provides streaming response aggregation that preserves completed model data.
/// </summary>
public static class StreamingResponseExtensions
{
    private const string LlamaRawResponseProperty = "llama.raw_response";
    private const string AnthropicContentBlockIndexProperty = "anthropic.content_block_index";

    /// <summary>
    /// Combines streaming updates into a response and preserves raw reasoning, completed text blocks, and Llama message framing.
    /// </summary>
    /// <param name="updates">The updates to aggregate, enumerated once.</param>
    /// <returns>The aggregated response with completed native content preserved for replay.</returns>
    /// <remarks>
    /// Llama's terminal update carries its raw message in response-scoped additional properties.
    /// For a single assistant message, this method also copies that string to the message's
    /// raw representation and additional properties so the message can be replayed in history.
    /// Response properties, including native timings, remain on the response. Reasoning content
    /// with a raw representation is kept as a separate entry so SDK coalescing cannot discard
    /// the provider data needed for replay. Tagged Anthropic text fragments are assembled per response
    /// and block index using the empty completion content's annotations and raw representation.
    /// Incomplete blocks retain their original fragments. Other content retains the SDK's aggregation behavior.
    /// </remarks>
    public static ChatResponse ToChatResponseWithRawRepresentation(this IEnumerable<ChatResponseUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ChatResponse response = ChatResponseExtensions.ToChatResponse(PreserveContent(updates));
        foreach (ChatMessage message in response.Messages)
        {
            RestoreTextBlocks(message);
            for (int i = 0; i < message.Contents.Count; i++)
            {
                if (message.Contents[i] is PreservedReasoningContent preserved)
                    message.Contents[i] = preserved.Content;
            }
        }

        if (response.Messages.Count == 1 && response.Messages[0].Role == ChatRole.Assistant &&
            response.AdditionalProperties?.TryGetValue(LlamaRawResponseProperty, out object? raw) == true && raw is string text)
        {
            ChatMessage message = response.Messages[0];
            message.RawRepresentation = text;
            (message.AdditionalProperties ??= new())[LlamaRawResponseProperty] = text;
        }

        return response;
    }

    private static IEnumerable<ChatResponseUpdate> PreserveContent(IEnumerable<ChatResponseUpdate> updates)
    {
        foreach (ChatResponseUpdate update in updates)
        {
            if (!update.Contents.Any(content => content is TextReasoningContent { RawRepresentation: not null } ||
                TryGetTextBlockIndex(content, out _)))
            {
                yield return update;
                continue;
            }

            ChatResponseUpdate copy = update.Clone();
            copy.Contents = update.Contents.Select(content =>
            {
                if (content is TextReasoningContent { RawRepresentation: not null } reasoning)
                    return (AIContent)new PreservedReasoningContent(reasoning);
                if (TryGetTextBlockIndex(content, out long index))
                    return new PreservedTextContent((TextContent)content, update.ResponseId, index);
                return content;
            }).ToList();
            yield return copy;
        }
    }

    private static bool TryGetTextBlockIndex(AIContent content, out long index)
    {
        if (content is TextContent &&
            content.AdditionalProperties?.TryGetValue(AnthropicContentBlockIndexProperty, out object? value) == true &&
            value is long blockIndex)
        {
            index = blockIndex;
            return true;
        }

        index = default;
        return false;
    }

    private static void RestoreTextBlocks(ChatMessage message)
    {
        Dictionary<(string? ResponseId, long BlockIndex), TextBlockGroup> groups = [];
        for (int i = 0; i < message.Contents.Count; i++)
        {
            if (message.Contents[i] is not PreservedTextContent preserved) continue;
            var key = (preserved.ResponseId, preserved.BlockIndex);
            if (!groups.TryGetValue(key, out TextBlockGroup? group))
                groups.Add(key, group = new TextBlockGroup(i));
            if (preserved.IsCompletion) group.Completion = preserved.Content;
            else group.Text.Append(preserved.Content.Text);
        }

        if (groups.Count == 0) return;

        List<AIContent> contents = new(message.Contents.Count);
        for (int i = 0; i < message.Contents.Count; i++)
        {
            if (message.Contents[i] is not PreservedTextContent preserved)
            {
                contents.Add(message.Contents[i]);
                continue;
            }

            TextBlockGroup group = groups[(preserved.ResponseId, preserved.BlockIndex)];
            if (group.Completion is not { } completion)
            {
                contents.Add(preserved.Content);
            }
            else if (i == group.FirstPosition)
            {
                contents.Add(new TextContent(group.Text.ToString())
                {
                    Annotations = completion.Annotations,
                    RawRepresentation = completion.RawRepresentation,
                    AdditionalProperties = completion.AdditionalProperties?.Clone()
                });
            }
        }
        message.Contents = contents;
    }

    // These wrappers intentionally depend only on the common AI types, not any provider SDK.
    private sealed class PreservedTextContent(TextContent content, string? responseId, long blockIndex) : AIContent
    {
        internal TextContent Content { get; } = content;
        internal string? ResponseId { get; } = responseId;
        internal long BlockIndex { get; } = blockIndex;
        internal bool IsCompletion => this.Content.Text.Length == 0 && this.Content.RawRepresentation is not null;
    }

    private sealed class TextBlockGroup(int firstPosition)
    {
        internal int FirstPosition { get; } = firstPosition;
        internal System.Text.StringBuilder Text { get; } = new();
        internal TextContent? Completion { get; set; }
    }

    private sealed class PreservedReasoningContent(TextReasoningContent content) : AIContent
    {
        internal TextReasoningContent Content { get; } = content;
    }
}
