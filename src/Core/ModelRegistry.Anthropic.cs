namespace Simulacrum.AI.Core;

/// <summary>
/// Provides built-in model definitions grouped by publisher.
/// </summary>
public partial class ModelRegistry
{
    /// <summary>
    /// Anthropic model definitions.
    /// </summary>
    public static class Anthropic
    {
        /// <summary>
        /// The built-in definition of Claude Haiku 5.5.
        /// </summary>
        public static readonly IModelInfo ClaudeHaiku55 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-haiku-5-5", "Claude Haiku 5.5",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.OptionalMax);

        /// <summary>
        /// The built-in definition of Claude Sonnet 5.5.
        /// </summary>
        public static readonly IModelInfo ClaudeSonnet55 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-sonnet-5-5", "Claude Sonnet 5.5",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// The built-in definition of Claude Sonnet 5.6.
        /// </summary>
        public static readonly IModelInfo ClaudeSonnet56 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-sonnet-5-6", "Claude Sonnet 5.5",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// The built-in definition of Claude Opus 5.5.
        /// </summary>
        public static readonly IModelInfo ClaudeOpus55 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-opus-5-5", "Claude Opus 5.5",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// The built-in definition of Claude Opus 5.6.
        /// </summary>
        public static readonly IModelInfo ClaudeOpus56 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-opus-5-6", "Claude Opus 5.6",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// The built-in definition of Claude Fable 5.1.
        /// </summary>
        public static readonly IModelInfo ClaudeFable51 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-fable-5-1", "Claude Fable 5.1",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// The built-in definition of Claude Mythos 5.1.
        /// </summary>
        public static readonly IModelInfo ClaudeMythos51 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-mythos-5-1", "Claude Mythos 5.1",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// The built-in definition of Claude Fable 5.2.
        /// </summary>
        public static readonly IModelInfo ClaudeFable52 = new ModelInfo(
            ModelPublishers.Anthropic,
            "claude-fable-5-2", "Claude Fable 5.2",
            128000, 1000000,
            Features.Functions,
            Modalities.Text | Modalities.Pdf | Modalities.Image,
            Modalities.Text,
            reasoning: ReasoningCapabilities.MandatoryMax);

        /// <summary>
        /// Gets all built-in Anthropic model definitions.
        /// </summary>
        public static IReadOnlyList<IModelInfo> AllModels =>
        [
            ClaudeHaiku55,
            ClaudeSonnet55,
            ClaudeSonnet56,
            ClaudeOpus55,
            ClaudeOpus56,
            ClaudeFable51,
            ClaudeMythos51,
            ClaudeFable52
        ];
    }
}