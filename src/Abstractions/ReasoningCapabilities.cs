using Microsoft.Extensions.AI;

namespace Simulacrum.AI
{
    /// <summary>
    /// Describes how a model handles reasoning/thinking.
    /// </summary>
    public sealed class ReasoningCapabilities
    {
        /// <summary>
        /// Shared instance for models that do not support reasoning.
        /// </summary>
        public static readonly ReasoningCapabilities None = new() { IsSupported = false };

        /// <summary>
        /// Gets a value indicating whether the model supports reasoning.
        /// </summary>
        public bool IsSupported { get; init; }

        /// <summary>
        /// Gets a value indicating whether reasoning can be fully disabled (mapped to "none" / off).
        /// When false, the lowest available effort (e.g., Minimal) is used instead of disabling.
        /// </summary>
        public bool CanDisable { get; init; }

        /// <summary>
        /// Gets the reasoning strategy used by the model.
        /// </summary>
        public ReasoningStrategy Strategy { get; init; }

        /// <summary>
        /// Gets the effort levels the model supports.
        /// Used for clamping: if the user picks an unsupported level, fall back to <see cref="DefaultEffort"/>.
        /// </summary>
        public ReasoningEffort[]? SupportedEfforts { get; init; }

        /// <summary>
        /// Gets the fallback effort when the requested level is not in <see cref="SupportedEfforts"/>.
        /// </summary>
        public ReasoningEffort DefaultEffort { get; init; } = ReasoningEffort.Medium;

        /// <summary>
        /// Gets the temperature the provider requires when reasoning is active.
        /// Null means the provider requires temperature to be unset (e.g., OpenAI).
        /// </summary>
        public float? RequiredTemperature { get; init; }

        /// <summary>
        /// Gets a value indicating whether TopP must be null when reasoning is enabled (e.g., OpenAI).
        /// </summary>
        public bool ClearTopP { get; init; }

        /// <summary>
        /// Gets the minimum token budget for <see cref="ReasoningStrategy.TokenBudget"/> strategy.
        /// </summary>
        public int MinTokenBudget { get; init; } = 1024;
    }

    /// <summary>
    /// How the model implements reasoning/thinking.
    /// </summary>
    public enum ReasoningStrategy
    {
        /// <summary>
        /// No reasoning.
        /// </summary>
        None,

        /// <summary>
        /// Adaptive reasoning (model decides budget or effort/thinking level).
        /// </summary>
        Adaptive,

        /// <summary>
        /// Anthropic token-budget thinking (fraction of MaxTokens).
        /// </summary>
        TokenBudget,

        /// <summary>
        /// OpenAI/Google effort/thinking levels (None/Low/Medium/High).
        /// </summary>
        EffortLevel
    }
}
