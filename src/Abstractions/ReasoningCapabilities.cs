using Microsoft.Extensions.AI;

namespace Simulacrum.AI
{
    /// <summary>
    /// Describes how a model handles reasoning/thinking.
    /// </summary>
    public sealed class ReasoningCapabilities
    {
        /// <summary>
        /// Whether the model supports reasoning.
        /// </summary>
        public bool IsSupported { get; init; }

        /// <summary>
        /// Whether reasoning can be fully disabled (mapped to "none" / off).
        /// When false, an explicit None effort is rejected; omit effort to use the provider default.
        /// </summary>
        public bool CanDisable { get; init; }

        /// <summary>
        /// Whether model supports the 'minimal' reasoning effort.
        /// </summary>
        public bool MinimalReasoning { get; init; }

        /// <summary>
        /// Whether model supports the 'max' reasoning effort.
        /// </summary>
        public bool MaxReasoning { get; init; }

        /// <summary>
        /// The standard effort levels the model supports. Null means the provider did not
        /// advertise a list; only provider defaults and controls confirmed by flags can be used.
        /// </summary>
        public ReasoningEffort[]? SupportedEfforts { get; init; }

        #region Presets

        public static readonly ReasoningCapabilities None = new()
        {
            IsSupported = false
        };

        public static readonly ReasoningCapabilities MandatoryPro = new()
        {
            IsSupported = true,
            MinimalReasoning = false,
            MaxReasoning = false,
            SupportedEfforts = [ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
        };

        public static readonly ReasoningCapabilities Optional = new()
        {
            IsSupported = true,
            CanDisable = true,
            MinimalReasoning = false,
            MaxReasoning = false,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
        };

        public static readonly ReasoningCapabilities MandatoryMax = new()
        {
            IsSupported = true,
            MinimalReasoning = false,
            MaxReasoning = true,
            SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
        };

        public static readonly ReasoningCapabilities OptionalMax = new()
        {
            IsSupported = true,
            CanDisable = true,
            MinimalReasoning = false,
            MaxReasoning = true,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
        };

        public static readonly ReasoningCapabilities Gemini4 = new()
        {
            IsSupported = true,
            MinimalReasoning = false,
            MaxReasoning = false,
            SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High]
        };

        public static readonly ReasoningCapabilities DeepSeek4 = new()
        {
            IsSupported = true,
            CanDisable = true,
            MinimalReasoning = false,
            MaxReasoning = true,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.High]
        };

        #endregion
    }
}
