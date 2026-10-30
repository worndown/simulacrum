using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Provides streaming response aggregation that preserves completed model data.
/// </summary>
public static class StreamingResponseExtensions
{
    private const string LlamaRawResponseProperty = "llama.raw_response";

    /// <summary>
    /// Combines streaming updates into a response and preserves completed Llama message framing.
    /// </summary>
    /// <param name="updates">The updates to aggregate, enumerated once.</param>
    /// <returns>The SDK-aggregated response with completed Llama raw data restored on its assistant message.</returns>
    /// <remarks>
    /// Llama's terminal update carries its raw message in response-scoped additional properties.
    /// For a single assistant message, this method also copies that string to the message's
    /// raw representation and additional properties so the message can be replayed in history.
    /// Response properties, including native timings, remain on the response. Other streams
    /// retain the SDK's aggregation behavior.
    /// </remarks>
    public static ChatResponse ToChatResponseWithRawRepresentation(this IEnumerable<ChatResponseUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ChatResponse response = ChatResponseExtensions.ToChatResponse(updates);
        if (response.Messages.Count == 1 && response.Messages[0].Role == ChatRole.Assistant &&
            response.AdditionalProperties?.TryGetValue(LlamaRawResponseProperty, out object? raw) == true && raw is string text)
        {
            ChatMessage message = response.Messages[0];
            message.RawRepresentation = text;
            (message.AdditionalProperties ??= new())[LlamaRawResponseProperty] = text;
        }

        return response;
    }
}
