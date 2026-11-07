namespace Simulacrum.AI
{
    /// <summary>
    /// Registry of known AI models and their configurations.
    /// </summary>
    public class ModelRegistry
    {
        /// <summary>
        /// OpenAI model definitions.
        /// </summary>
        public static class OpenAI
        {
            public static readonly IModelInfo Gpt54Nano = new ModelInfo(Provider.OpenAI, "gpt-5.4-nano", "GPT-5.4 nano", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            public static readonly IModelInfo Gpt54Mini = new ModelInfo(Provider.OpenAI, "gpt-5.4-mini", "GPT-5.4 mini", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            public static readonly IModelInfo Gpt54 = new ModelInfo(Provider.OpenAI, "gpt-5.4", "GPT-5.4", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            public static readonly IModelInfo Gpt54Pro = new ModelInfo(Provider.OpenAI, "gpt-5.4-pro", "GPT-5.4 pro", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryPro);

            public static readonly IModelInfo Gpt55 = new ModelInfo(Provider.OpenAI, "gpt-5.5", "GPT-5.5", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);
            public static readonly IModelInfo Gpt55Pro = new ModelInfo(Provider.OpenAI, "gpt-5.5-pro", "GPT-5.5 pro", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryPro);

            public static readonly IModelInfo Gpt56Luna = new ModelInfo(Provider.OpenAI, "gpt-5.6-luna", "GPT-5.6 Luna", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt56Terra = new ModelInfo(Provider.OpenAI, "gpt-5.6-terra", "GPT-5.6 Terra", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt56Sol = new ModelInfo(Provider.OpenAI, "gpt-5.6-sol", "GPT-5.6 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt6Luna = new ModelInfo(Provider.OpenAI, "gpt-6-luna", "GPT-6 Luna", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt61Terra = new ModelInfo(Provider.OpenAI, "gpt-6.1-terra", "GPT-6.1 Terra", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt61Sol = new ModelInfo(Provider.OpenAI, "gpt-6.1-sol", "GPT-6.1 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                Gpt54Nano,
                Gpt54Mini,
                Gpt54,
                Gpt54Pro,
                Gpt55,
                Gpt55Pro,
                Gpt56Luna,
                Gpt56Terra,
                Gpt56Sol,
                Gpt6Luna,
                Gpt61Terra,
                Gpt61Sol
            ];
        }

        /// <summary>
        /// Azure OpenAI model definitions (at the moment identical to OpenAI at this).
        /// </summary>
        public static class AzureOpenAI
        {
            public static readonly IModelInfo Gpt54Nano = new ModelInfo(Provider.Azure, "gpt-5.4-nano", "GPT-5.4 nano", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            public static readonly IModelInfo Gpt54Mini = new ModelInfo(Provider.Azure, "gpt-5.4-mini", "GPT-5.4 mini", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            public static readonly IModelInfo Gpt54 = new ModelInfo(Provider.Azure, "gpt-5.4", "GPT-5.4", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            public static readonly IModelInfo Gpt54Pro = new ModelInfo(Provider.Azure, "gpt-5.4-pro", "GPT-5.4 pro", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryPro);

            public static readonly IModelInfo Gpt55 = new ModelInfo(Provider.Azure, "gpt-5.5", "GPT-5.5", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);
            public static readonly IModelInfo Gpt55Pro = new ModelInfo(Provider.Azure, "gpt-5.5-pro", "GPT-5.5 pro", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryPro);

            public static readonly IModelInfo Gpt56Luna = new ModelInfo(Provider.Azure, "gpt-5.6-luna", "GPT-5.6 Luna", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt56Terra = new ModelInfo(Provider.Azure, "gpt-5.6-terra", "GPT-5.6 Terra", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt56Sol = new ModelInfo(Provider.Azure, "gpt-5.6-sol", "GPT-5.6 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt6Luna = new ModelInfo(Provider.Azure, "gpt-6-luna", "GPT-6 Luna", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt61Terra = new ModelInfo(Provider.Azure, "gpt-6.1-terra", "GPT-6.1 Terra", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo Gpt61Sol = new ModelInfo(Provider.Azure, "gpt-6.1-sol", "GPT-6.1 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                Gpt54Nano,
                Gpt54Mini,
                Gpt54,
                Gpt54Pro,
                Gpt55,
                Gpt55Pro,
                Gpt56Luna,
                Gpt56Terra,
                Gpt56Sol,
                Gpt6Luna,
                Gpt61Terra,
                Gpt61Sol
            ];
        }

        /// <summary>
        /// Anthropic model definitions.
        /// </summary>
        public static class Anthropic
        {
            public static readonly IModelInfo ClaudeHaiku55 = new ModelInfo(Provider.Anthropic, "claude-haiku-5-5", "Claude Haiku 5.5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Pdf | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            public static readonly IModelInfo ClaudeSonnet55 = new ModelInfo(Provider.Anthropic, "claude-sonnet-5-5", "Claude Sonnet 5.5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Pdf | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            public static readonly IModelInfo ClaudeOpus55 = new ModelInfo(Provider.Anthropic, "claude-opus-5-5", "Claude Opus 5.5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Pdf | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            public static readonly IModelInfo ClaudeFable51 = new ModelInfo(Provider.Anthropic, "claude-fable-5-1", "Claude Fable 5.1", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Pdf | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            public static readonly IModelInfo ClaudeMythos51 = new ModelInfo(Provider.Anthropic, "claude-mythos-5-1", "Claude Mythos 5.1", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Pdf | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                ClaudeHaiku55,
                ClaudeSonnet55,
                ClaudeOpus55,
                ClaudeFable51,
                ClaudeMythos51
            ];
        }

        /// <summary>
        /// Google model definitions.
        /// </summary>
        public static class Google
        {
            public static readonly IModelInfo Gemini38Flash = new ModelInfo(Provider.Google, "gemini-3.8-flash", "Gemini 3.8 Flash", 65536, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Gemini4);

            public static readonly IModelInfo Gemini4Argon = new ModelInfo(Provider.Google, "gemini-4-argon", "Gemini 4 Argon", 65536, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Gemini4);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                Gemini38Flash,
                Gemini4Argon
            ];
        }

        /// <summary>
        /// DeepSeek model definitions.
        /// </summary>
        public static class DeepSeek
        {
            public static readonly IModelInfo DeepSeek4Flash = new ModelInfo(Provider.DeepSeek, "deepseek-flash", "DeepSeek-V4.1-Flash", 393216, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.DeepSeek4);

            public static readonly IModelInfo DeepSeek4Pro = new ModelInfo(Provider.DeepSeek, "deepseek-v4-pro", "DeepSeek-V4-Pro", 393216, 1048576,
                Features.Functions,
                Modalities.Text,
                Modalities.Text,
                reasoning: ReasoningCapabilities.DeepSeek4);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                DeepSeek4Flash,
                DeepSeek4Pro
            ];
        }
    }
}
