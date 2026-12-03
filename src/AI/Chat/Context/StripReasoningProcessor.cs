using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Context
{
    /// <summary>
    /// Removes <see cref="TextReasoningContent"/> from completed-turn history. Reasoning is the model's
    /// per-turn scratchpad: it carries no value as context for later turns, is not shown in the UI, and
    /// resending stale reasoning (with its provider signature) can trigger provider validation/ordering
    /// errors. Messages left empty after stripping are dropped. Original messages are never mutated —
    /// changed messages are shallow clones that preserve identity and metadata.
    /// </summary>
    public sealed class StripReasoningProcessor : IContextProcessor
    {
        /// <summary>
        /// Removes reasoning content and drops messages left empty, preserving the original messages.
        /// </summary>
        /// <inheritdoc />
        public ValueTask<IReadOnlyList<ChatMessage>> ProcessAsync(
            IReadOnlyList<ChatMessage> messages,
            ContextProcessingContext context,
            CancellationToken cancellationToken = default)
        {
            List<ChatMessage>? filtered = null;

            for (int i = 0; i < messages.Count; i++)
            {
                ChatMessage message = messages[i];
                if (!message.Contents.Any(static c => c is TextReasoningContent))
                {
                    filtered?.Add(message);
                    continue;
                }

                // First message that needs changing: copy the untouched prefix, then diverge.
                filtered ??= new List<ChatMessage>(messages.Take(i));

                List<AIContent> kept = message.Contents.Where(static c => c is not TextReasoningContent).ToList();
                if (kept.Count > 0)
                {
                    filtered.Add(CloneWith(message, kept));
                }

                // else: the message was purely reasoning — drop it.
            }

            // No reasoning found anywhere → return the original list unchanged (no allocation).
            return new ValueTask<IReadOnlyList<ChatMessage>>(filtered ?? messages);
        }

        /// <summary>
        /// Creates a shallow clone of <paramref name="source"/> with a replaced content list, preserving
        /// role, identity, and metadata.
        /// </summary>
        private static ChatMessage CloneWith(ChatMessage source, IList<AIContent> contents)
            => new(source.Role, contents)
            {
                AuthorName = source.AuthorName,
                MessageId = source.MessageId,
                CreatedAt = source.CreatedAt,
                AdditionalProperties = source.AdditionalProperties,
            };
    }
}