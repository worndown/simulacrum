using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Context
{
    /// <summary>
    /// Builds the outbound model context from a conversation's completed-turn history by running it
    /// through an ordered pipeline of <see cref="IContextProcessor"/> steps. The persisted transcript
    /// stays full-fidelity; shaping (stripping, collapsing, compaction) happens only here, on the way
    /// to the model. Only completed turns are passed in — the in-flight turn is always sent verbatim.
    /// </summary>
    public interface IChatContextBuilder
    {
        /// <summary>
        /// Runs <paramref name="history"/> through the configured processors and returns the resulting
        /// message sequence. Returns the input unchanged when no processor applies.
        /// </summary>
        ValueTask<IReadOnlyList<ChatMessage>> BuildAsync(
            IReadOnlyList<ChatMessage> history,
            ContextProcessingContext context,
            CancellationToken cancellationToken = default);
    }
}