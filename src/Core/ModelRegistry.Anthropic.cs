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
        public static readonly ModelInfo ClaudeHaiku55 = new ModelInfo("claude-haiku-5-5")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Haiku 5.5",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Sonnet 5.5.
        /// </summary>
        public static readonly ModelInfo ClaudeSonnet55 = new ModelInfo("claude-sonnet-5-5")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Sonnet 5.5",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Sonnet 5.6.
        /// </summary>
        public static readonly ModelInfo ClaudeSonnet56 = new ModelInfo("claude-sonnet-5-6")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Sonnet 5.5",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Opus 5.5.
        /// </summary>
        public static readonly ModelInfo ClaudeOpus55 = new ModelInfo("claude-opus-5-5")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Opus 5.5",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Opus 5.6.
        /// </summary>
        public static readonly ModelInfo ClaudeOpus56 = new ModelInfo("claude-opus-5-6")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Opus 5.6",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Fable 5.1.
        /// </summary>
        public static readonly ModelInfo ClaudeFable51 = new ModelInfo("claude-fable-5-1")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Fable 5.1",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Mythos 5.1.
        /// </summary>
        public static readonly ModelInfo ClaudeMythos51 = new ModelInfo("claude-mythos-5-1")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Mythos 5.1",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Claude Fable 5.2.
        /// </summary>
        public static readonly ModelInfo ClaudeFable52 = new ModelInfo("claude-fable-5-2")
        {
            Publisher = ModelPublishers.Anthropic,
            Name = "Claude Fable 5.2",
            MaxOutputTokens = 128000,
            ContextLength = 1000000,
            InputModality = Modalities.Text | Modalities.Pdf | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// Gets all built-in Anthropic model definitions.
        /// </summary>
        public static IReadOnlyList<ModelInfo> AllModels =>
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