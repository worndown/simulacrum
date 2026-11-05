using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Provides streaming response aggregation that preserves completed model data.
/// </summary>
public static class StreamingResponseExtensions
{
    private const string LlamaRawResponseProperty = "llama.raw_response";

    /// <summary>
    /// Combines streaming updates into a response and preserves raw reasoning items and completed Llama message framing.
    /// </summary>
    /// <param name="updates">The updates to aggregate, enumerated once.</param>
    /// <returns>The aggregated response with raw reasoning items and completed Llama message data preserved.</returns>
    /// <remarks>
    /// Llama's terminal update carries its raw message in response-scoped additional properties.
    /// For a single assistant message, this method also copies that string to the message's
    /// raw representation and additional properties so the message can be replayed in history.
    /// Response properties, including native timings, remain on the response. Reasoning content
    /// with a raw representation is kept as a separate entry so SDK coalescing cannot discard
    /// the provider data needed for replay. Other content retains the SDK's aggregation behavior.
    /// </remarks>
    public static ChatResponse ToChatResponseWithRawRepresentation(this IEnumerable<ChatResponseUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ChatResponse response = ChatResponseExtensions.ToChatResponse(PreserveReasoning(updates));
        foreach (ChatMessage message in response.Messages)
        {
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

    private static IEnumerable<ChatResponseUpdate> PreserveReasoning(IEnumerable<ChatResponseUpdate> updates)
    {
        foreach (ChatResponseUpdate update in updates)
        {
            if (!update.Contents.Any(content => content is TextReasoningContent { RawRepresentation: not null }))
            {
                yield return update;
                continue;
            }

            ChatResponseUpdate copy = update.Clone();
            copy.Contents = update.Contents.Select(content =>
                content is TextReasoningContent { RawRepresentation: not null } reasoning
                    ? (AIContent)new PreservedReasoningContent(reasoning)
                    : content).ToList();
            yield return copy;
        }
    }

    private sealed class PreservedReasoningContent(TextReasoningContent content) : AIContent
    {
        internal TextReasoningContent Content { get; } = content;
    }
}
