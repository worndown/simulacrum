using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Chat.Context
{
    /// <summary>
    /// Ancillary information available to <see cref="ChatOptions"/> steps. Carries the request's
    /// <see cref="ChatClientMetadata"/> and the driving client's <see cref="IContextProcessor"/> (provider,
    /// default model) so processors can make provider- or budget-aware decisions — for example a
    /// compaction step sizing the history against a model's context window. Add members here as future
    /// processors require more request context.
    /// </summary>
    public sealed class ContextProcessingContext
    {
        /// <summary>
        /// Options for the in-flight request (model, tools, ...).
        /// </summary>
        public ChatOptions? Options { get; init; }

        /// <summary>
        /// Metadata of the chat client driving the turn (provider, default model). May be null.
        /// </summary>
        public ChatClientMetadata? ClientMetadata { get; init; }
    }
}