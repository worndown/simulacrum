using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Context
{
    /// <summary>
    /// Default <see cref="IChatContextBuilder"/>: applies an ordered list of
    /// <see cref="IContextProcessor"/> steps, threading each step's output into the next. An empty
    /// pipeline is an identity transform. Compose behavior by supplying processors in the desired order
    /// (e.g. strip reasoning → collapse tool calls → compact when over budget).
    /// </summary>
    public sealed class ContextBuilder : IChatContextBuilder
    {
        private readonly IReadOnlyList<IContextProcessor> processors;

        /// <summary>
        /// Creates the builder over an ordered pipeline of processors (applied in sequence).
        /// </summary>
        public ContextBuilder(IEnumerable<IContextProcessor> processors)
        {
            ArgumentNullException.ThrowIfNull(processors);
            this.processors = processors.ToList();
        }

        /// <summary>
        /// Applies each processor in order to build the outbound message context.
        /// </summary>
        /// <inheritdoc />
        public async ValueTask<IReadOnlyList<ChatMessage>> BuildAsync(
            IReadOnlyList<ChatMessage> history,
            ContextProcessingContext context,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(history);
            ArgumentNullException.ThrowIfNull(context);

            IReadOnlyList<ChatMessage> current = history;
            foreach (IContextProcessor processor in this.processors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current = await processor.ProcessAsync(current, context, cancellationToken).ConfigureAwait(false);
            }

            return current;
        }
    }
}