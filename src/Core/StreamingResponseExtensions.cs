using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Provides streaming response aggregation that preserves completed model data.
/// </summary>
public static class StreamingResponseExtensions
{
    private const string LlamaRawResponseProperty = "llama.raw_response";
    private const string AnthropicContentBlockIndexProperty = "anthropic.content_block_index";
    private const string OpenAIOutputIndexProperty = "openai.responses.output_index";
    private const string OpenAIContentIndexProperty = "openai.responses.content_index";
    private const string OpenAICompletedTextProperty = "openai.responses.completed_text";
    private const string GoogleFragmentIdProperty = "google.fragment_id";
    private const string GoogleCompletedTextProperty = "google.completed_text";
    private const string GoogleAttributionOnlyProperty = "google.attribution_only";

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
    /// OpenAI text parts use integer output and content indices under <c>openai.responses.output_index</c>
    /// and <c>openai.responses.content_index</c>. Parts are associated by provider, response ID and indices.
    /// A completion carrier's <c>openai.responses.completed_text</c> replaces that part's fragments with
    /// exact completed text at the carrier's position, retaining native objects and annotation references.
    /// Duplicate carriers do not repeat text or citations. Ordinary SDK aggregation supports display;
    /// exact OpenAI part association and replay require this helper, also used by in-memory Conversation.
    /// Google fragments use opaque <c>google.fragment_id</c> identities. Empty carriers supply exact
    /// <c>google.completed_text</c>, annotations and native parts, restoring each fragment at its original
    /// position without moving intervening reasoning or media. These identities and completed strings
    /// are also recognized after JSON/SQLite capture. Attribution-only carriers without a fragment
    /// remain empty; informational search content is retained. Google replay skips those empty carriers
    /// and search entries. Protected reasoning signatures remain separate entries after native data is lost.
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
            if (!update.Contents.Any(content => ShouldPreserveReasoning(content) ||
                TryGetTextPartKey(content, update.ResponseId, out _)))
            {
                yield return update;
                continue;
            }

            ChatResponseUpdate copy = update.Clone();
            copy.Contents = update.Contents.Select(content =>
            {
                if (content is TextReasoningContent reasoning && ShouldPreserveReasoning(content))
                    return (AIContent)new PreservedReasoningContent(reasoning);
                if (TryGetTextPartKey(content, update.ResponseId, out TextPartKey key))
                    return new PreservedTextContent((TextContent)content, key);
                return content;
            }).ToList();
            yield return copy;
        }
    }

    private static bool TryGetTextPartKey(AIContent content, string? responseId, out TextPartKey key)
    {
        if (content is TextContent &&
            content.AdditionalProperties?.TryGetValue(GoogleFragmentIdProperty, out object? fragment) == true && GetString(fragment) is { } fragmentId)
        {
            key = new(TextProvider.Google, responseId, 0, 0, fragmentId);
            return true;
        }
        if (content is TextContent &&
            content.AdditionalProperties?.TryGetValue(OpenAIOutputIndexProperty, out object? output) == true && output is int outputIndex &&
            content.AdditionalProperties.TryGetValue(OpenAIContentIndexProperty, out object? part) && part is int contentIndex)
        {
            key = new(TextProvider.OpenAI, responseId, outputIndex, contentIndex);
            return true;
        }

        if (content is TextContent &&
            content.AdditionalProperties?.TryGetValue(AnthropicContentBlockIndexProperty, out object? value) == true &&
            value is long blockIndex)
        {
            key = new(TextProvider.Anthropic, responseId, 0, blockIndex);
            return true;
        }

        key = default;
        return false;
    }

    private static void RestoreTextBlocks(ChatMessage message)
    {
        Dictionary<TextPartKey, TextBlockGroup> groups = [];
        for (int i = 0; i < message.Contents.Count; i++)
        {
            if (message.Contents[i] is not PreservedTextContent preserved) continue;
            TextPartKey key = preserved.Key;
            if (!groups.TryGetValue(key, out TextBlockGroup? group))
                groups.Add(key, group = new TextBlockGroup(i));
            if (preserved.IsCompletion)
            {
                if (key.Provider == TextProvider.Anthropic || group.Completion is null)
                {
                    group.Completion = preserved.Content;
                    group.CompletionPosition = i;
                }
            }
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

            TextBlockGroup group = groups[preserved.Key];
            if (group.Completion is not { } completion)
            {
                contents.Add(preserved.Content);
            }
            else if (i == (preserved.Key.Provider == TextProvider.OpenAI ? group.CompletionPosition : group.FirstPosition))
            {
                string text = preserved.Key.Provider switch
                {
                    TextProvider.OpenAI => (string)completion.AdditionalProperties![OpenAICompletedTextProperty]!,
                    TextProvider.Google => GetString(completion.AdditionalProperties![GoogleCompletedTextProperty])!,
                    _ => group.Text.ToString()
                };
                AdditionalPropertiesDictionary? properties = completion.AdditionalProperties?.Clone();
                if (preserved.Key.Provider == TextProvider.Google)
                {
                    properties?.Remove(GoogleAttributionOnlyProperty);
                    properties?.Remove(GoogleCompletedTextProperty);
                }
                contents.Add(new TextContent(text)
                {
                    Annotations = completion.Annotations,
                    RawRepresentation = completion.RawRepresentation,
                    AdditionalProperties = properties
                });
            }
        }
        message.Contents = contents;
    }

    // These wrappers intentionally depend only on the common AI types, not any provider SDK.
    private enum TextProvider { Anthropic, OpenAI, Google }

    private readonly record struct TextPartKey(TextProvider Provider, string? ResponseId, long OutputIndex, long ContentIndex, string? FragmentId = null);

    private sealed class PreservedTextContent(TextContent content, TextPartKey key) : AIContent
    {
        internal TextContent Content { get; } = content;
        internal TextPartKey Key { get; } = key;
        internal bool IsCompletion => this.Key.Provider switch
        {
            TextProvider.OpenAI => this.Content.AdditionalProperties?.TryGetValue(OpenAICompletedTextProperty, out object? text) == true && text is string,
            TextProvider.Google => this.Content.AdditionalProperties?.TryGetValue(GoogleCompletedTextProperty, out object? text) == true && GetString(text) is not null,
            _ => this.Content.Text.Length == 0 && this.Content.RawRepresentation is not null
        };
    }

    private sealed class TextBlockGroup(int firstPosition)
    {
        internal int FirstPosition { get; } = firstPosition;
        internal int CompletionPosition { get; set; }
        internal System.Text.StringBuilder Text { get; } = new();
        internal TextContent? Completion { get; set; }
    }

    private sealed class PreservedReasoningContent(TextReasoningContent content) : AIContent
    {
        internal TextReasoningContent Content { get; } = content;
    }

    private static bool ShouldPreserveReasoning(AIContent content) => content is TextReasoningContent reasoning &&
        (reasoning.RawRepresentation is not null || reasoning.ProtectedData is not null ||
         reasoning.AdditionalProperties?.ContainsKey(GoogleFragmentIdProperty) == true);

    private static string? GetString(object? value) => value switch
    {
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        _ => null
    };
}
