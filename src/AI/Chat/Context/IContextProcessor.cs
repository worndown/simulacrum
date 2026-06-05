using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Context
{
    /// <summary>
    /// A single transformation step in the outbound context pipeline. Given a conversation's
    /// completed-turn history, returns the messages to forward to the model — e.g. stripping
    /// ephemeral reasoning, collapsing tool exchanges, or compacting old turns into a summary.
    /// <para>
    /// Processors must treat their input as immutable: never mutate the supplied messages or their
    /// content, because the same instances back the persisted, full-fidelity transcript. To change a
    /// message, emit a clone.
    /// </para>
    /// </summary>
    public interface IContextProcessor
    {
        /// <summary>
        /// Transforms <paramref name="messages"/> into the sequence the next stage (or the model)
        /// should see. May be asynchronous (e.g. a summarization step that calls a model).
        /// </summary>
        ValueTask<IReadOnlyList<ChatMessage>> ProcessAsync(
            IReadOnlyList<ChatMessage> messages,
            ContextProcessingContext context,
            CancellationToken cancellationToken = default);
    }
}