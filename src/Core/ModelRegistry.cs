using Microsoft.Extensions.AI;

namespace Simulacrum.AI
{
    /// <summary>
    /// Registry of known AI models and their configurations.
    /// </summary>
    public class ModelRegistry
    {
        #region Anthropic ReasoningCapabilities instances

        private static readonly ReasoningCapabilities AnthropicAdaptive = new()
        {
            IsSupported = true,
            CanDisable = true,
            Strategy = ReasoningStrategy.Adaptive,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High],
            RequiredTemperature = 1.0f,
            ClearTopP = true,
        };

        private static readonly ReasoningCapabilities AnthropicAdaptiveMax = new()
        {
            IsSupported = true,
            CanDisable = true,
            Strategy = ReasoningStrategy.Adaptive,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh],
            RequiredTemperature = 1.0f,
            ClearTopP = true,
        };

        private static readonly ReasoningCapabilities AnthropicTokenBudget = new()
        {
            IsSupported = true,
            CanDisable = true,
            Strategy = ReasoningStrategy.TokenBudget,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High],
            RequiredTemperature = 1.0f,
            ClearTopP = true,
            MinTokenBudget = 1024,
        };

        #endregion

        #region OpenAI ReasoningCapabilities instances

        private static readonly ReasoningCapabilities OpenAIEffortNoneToMax = new()
        {
            IsSupported = true,
            CanDisable = true,
            Strategy = ReasoningStrategy.EffortLevel,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh],
            ClearTopP = true,
        };

        private static readonly ReasoningCapabilities OpenAIEffortMediumOnly = new()
        {
            IsSupported = true,
            CanDisable = false,
            Strategy = ReasoningStrategy.EffortLevel,
            SupportedEfforts = [ReasoningEffort.Medium],
            DefaultEffort = ReasoningEffort.Medium,
            ClearTopP = true,
        };

        private static readonly ReasoningCapabilities OpenAIEffortHighOnly = new()
        {
            IsSupported = true,
            CanDisable = false,
            Strategy = ReasoningStrategy.EffortLevel,
            SupportedEfforts = [ReasoningEffort.High],
            DefaultEffort = ReasoningEffort.High,
            ClearTopP = true,
        };

        #endregion

        #region Google ReasoningCapabilities instances

        private static readonly ReasoningCapabilities GeminiFlash = new()
        {
            IsSupported = true,
            CanDisable = true,
            Strategy = ReasoningStrategy.EffortLevel,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High],
        };

        private static readonly ReasoningCapabilities GeminiPro = new()
        {
            IsSupported = true,
            CanDisable = false,
            Strategy = ReasoningStrategy.EffortLevel,
            SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.High],
            DefaultEffort = ReasoningEffort.High,
        };

        #endregion

        #region DeepSeek ReasoningCapabilities instances

        /// <summary>
        /// In thinking mode DeepSeek ignores `temperature`, `top_p`, `presence_penalty`, and `frequency_penalty`.
        /// Presence of any of these parameters won't trigger an error - instead they are silently ignored.
        /// </summary>
        private static readonly ReasoningCapabilities DeepSeek4 = new()
        {
            IsSupported = true,
            CanDisable = true,
            Strategy = ReasoningStrategy.EffortLevel,
            SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.High, ReasoningEffort.ExtraHigh],
            DefaultEffort = ReasoningEffort.High
        };

        #endregion

        /// <summary>
        /// OpenAI model definitions.
        /// </summary>
        public static class OpenAI
        {
            public static readonly IModelInfo Gpt53Chat = new ModelInfo(Provider.OpenAI, "gpt-5.3-chat-latest", "GPT-5.3 chat", 16384, 128000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortMediumOnly);

            public static readonly IModelInfo Gpt54 = new ModelInfo(Provider.OpenAI, "gpt-5.4", "GPT-5.4", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt54Pro = new ModelInfo(Provider.OpenAI, "gpt-5.4-pro", "GPT-5.4 pro", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortHighOnly);

            public static readonly IModelInfo Gpt54Mini = new ModelInfo(Provider.OpenAI, "gpt-5.4-mini", "GPT-5.4 mini", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt54Nano = new ModelInfo(Provider.OpenAI, "gpt-5.4-nano", "GPT-5.4 nano", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt55 = new ModelInfo(Provider.OpenAI, "gpt-5.5", "GPT-5.5", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt56Luna = new ModelInfo(Provider.OpenAI, "gpt-5.6-luna", "GPT-5.6 Luna", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration | HostedTools.Skills | HostedTools.MCP | HostedTools.HostedShell,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt56Terra = new ModelInfo(Provider.OpenAI, "gpt-5.6-terra", "GPT-5.6 Terra", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration | HostedTools.Skills | HostedTools.MCP | HostedTools.HostedShell,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt56Sol = new ModelInfo(Provider.OpenAI, "gpt-5.6-sol", "GPT-5.6 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration | HostedTools.Skills | HostedTools.MCP | HostedTools.HostedShell,
                reasoning: OpenAIEffortNoneToMax);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                Gpt53Chat,
                Gpt54,
                Gpt54Pro,
                Gpt54Mini,
                Gpt54Nano,
                Gpt55,
                Gpt56Luna,
                Gpt56Terra,
                Gpt56Sol
            ];
        }

        /// <summary>
        /// Azure OpenAI model definitions (at the moment identical to OpenAI at this).
        /// </summary>
        public static class AzureOpenAI
        {
            public static readonly IModelInfo Gpt54 = new ModelInfo(Provider.Azure, "gpt-5.4", "GPT-5.4", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt54Pro = new ModelInfo(Provider.Azure, "gpt-5.4-pro", "GPT-5.4 pro", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch,
                reasoning: OpenAIEffortHighOnly);

            public static readonly IModelInfo Gpt54Mini = new ModelInfo(Provider.Azure, "gpt-5.4-mini", "GPT-5.4 mini", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt54Nano = new ModelInfo(Provider.Azure, "gpt-5.4-nano", "GPT-5.4 nano", 128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt55 = new ModelInfo(Provider.Azure, "gpt-5.5", "GPT-5.5", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt56Sol = new ModelInfo(Provider.Azure, "gpt-5.6-sol", "GPT-5.6 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration | HostedTools.Skills | HostedTools.MCP | HostedTools.HostedShell,
                reasoning: OpenAIEffortNoneToMax);

            public static readonly IModelInfo Gpt61Sol = new ModelInfo(Provider.Azure, "gpt-6.1-sol", "GPT-6.1 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.ImageGeneration | HostedTools.Skills | HostedTools.MCP | HostedTools.HostedShell,
                reasoning: OpenAIEffortNoneToMax);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                Gpt54,
                Gpt54Pro,
                Gpt54Mini,
                Gpt54Nano,
                Gpt55,
                Gpt56Sol,
                Gpt61Sol
            ];
        }

        /// <summary>
        /// Anthropic model definitions.
        /// </summary>
        public static class Anthropic
        {
            public static readonly IModelInfo ClaudeHaiku45 = new ModelInfo(Provider.Anthropic, "claude-haiku-4-5", "Claude Haiku 4.5", 64000, 200000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicTokenBudget);

            public static readonly IModelInfo ClaudeSonnet46 = new ModelInfo(Provider.Anthropic, "claude-sonnet-4-6", "Claude Sonnet 4.6", 64000, 200000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptive);

            public static readonly IModelInfo ClaudeSonnet5 = new ModelInfo(Provider.Anthropic, "claude-sonnet-5", "Claude Sonnet 5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeOpus46 = new ModelInfo(Provider.Anthropic, "claude-opus-4-6", "Claude Opus 4.6", 128000, 200000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeOpus47 = new ModelInfo(Provider.Anthropic, "claude-opus-4-7", "Claude Opus 4.7", 128000, 200000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeOpus48 = new ModelInfo(Provider.Anthropic, "claude-opus-4-8", "Claude Opus 4.8", 128000, 200000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeOpus5 = new ModelInfo(Provider.Anthropic, "claude-opus-5", "Claude Opus 5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeFable5 = new ModelInfo(Provider.Anthropic, "claude-fable-5", "Claude Fable 5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeFable51 = new ModelInfo(Provider.Anthropic, "claude-fable-5-1", "Claude Fable 5.1", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeMythos5 = new ModelInfo(Provider.Anthropic, "claude-mythos-5", "Claude Mythos 5", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static readonly IModelInfo ClaudeMythos51 = new ModelInfo(Provider.Anthropic, "claude-mythos-5-1", "Claude Mythos 5.1", 128000, 1000000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.WebFetch | HostedTools.CodeExecution,
                reasoning: AnthropicAdaptiveMax);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                ClaudeHaiku45,
                ClaudeSonnet46,
                ClaudeSonnet5,
                ClaudeOpus46,
                ClaudeOpus47,
                ClaudeOpus48,
                ClaudeOpus5,
                ClaudeFable5,
                ClaudeFable51,
                ClaudeMythos5,
                ClaudeMythos51
            ];
        }

        /// <summary>
        /// Google model definitions.
        /// </summary>
        public static class Google
        {
            public static readonly IModelInfo Gemini35Flash = new ModelInfo(Provider.Google, "gemini-3.5-flash", "Gemini 3.5 Flash", 65536, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.CodeExecution,
                reasoning: GeminiFlash);

            public static readonly IModelInfo Gemini31Pro = new ModelInfo(Provider.Google, "gemini-3.1-pro-preview", "Gemini 3.1 Pro", 65536, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
                Modalities.Text,
                HostedTools.WebSearch | HostedTools.FileSearch | HostedTools.CodeExecution,
                reasoning: GeminiPro);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                Gemini35Flash,
                Gemini31Pro
            ];
        }

        /// <summary>
        /// DeepSeek model definitions.
        /// </summary>
        public static class DeepSeek
        {
            public static readonly IModelInfo DeepSeek4Flash = new ModelInfo(Provider.DeepSeek, "deepseek-v4-flash", "DeepSeek-V4-Flash", 384000, 1000000,
                Features.Functions,
                Modalities.Text,
                Modalities.Text,
                HostedTools.None,
                reasoning: DeepSeek4);

            public static readonly IModelInfo DeepSeek4Pro = new ModelInfo(Provider.DeepSeek, "deepseek-v4-pro", "DeepSeek-V4-Pro", 384000, 1000000,
                Features.Functions,
                Modalities.Text,
                Modalities.Text,
                HostedTools.None,
                reasoning: DeepSeek4);

            public static IReadOnlyList<IModelInfo> AllModels =>
            [
                DeepSeek4Flash,
                DeepSeek4Pro
            ];
        }
    }
}
