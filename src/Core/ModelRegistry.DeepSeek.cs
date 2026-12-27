namespace Simulacrum.AI.Core;

/// <summary>
/// Provides built-in model definitions grouped by publisher.
/// </summary>
public partial class ModelRegistry
{
    /// <summary>
    /// DeepSeek model definitions.
    /// </summary>
    public static class DeepSeek
    {
        /// <summary>
        /// The built-in definition of DeepSeek-V4.1-Flash.
        /// </summary>
        public static readonly ModelInfo DeepSeek4Flash = new ModelInfo("deepseek-flash")
        {
            Publisher = ModelPublishers.DeepSeek,
            Name = "DeepSeek-V4.1-Flash",
            MaxOutputTokens = 393216,
            ContextLength = 1048576,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.DeepSeek4,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of DeepSeek-V4-Pro.
        /// </summary>
        public static readonly ModelInfo DeepSeek4Pro = new ModelInfo("deepseek-v4-pro")
        {
            Publisher = ModelPublishers.DeepSeek,
            Name = "DeepSeek-V4-Pro",
            MaxOutputTokens = 393216,
            ContextLength = 1048576,
            InputModality = Modalities.Text,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.DeepSeek4,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// Gets all built-in DeepSeek model definitions.
        /// </summary>
        public static IReadOnlyList<ModelInfo> AllModels =>
        [
            DeepSeek4Flash,
            DeepSeek4Pro
        ];
    }
}