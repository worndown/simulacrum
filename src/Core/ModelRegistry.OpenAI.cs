namespace Simulacrum.AI
{
    /// <summary>
    /// Provides built-in model definitions grouped by publisher.
    /// </summary>
    public partial class ModelRegistry
    {
        /// <summary>
        /// OpenAI model definitions.
        /// </summary>
        public static class OpenAI
        {
            /// <summary>
            /// The built-in definition of GPT-5.4 nano.
            /// </summary>
            public static readonly IModelInfo Gpt54Nano = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.4-nano", "GPT-5.4 nano",
                128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            /// <summary>
            /// The built-in definition of GPT-5.4 mini.
            /// </summary>
            public static readonly IModelInfo Gpt54Mini = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.4-mini", "GPT-5.4 mini",
                128000, 400000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            /// <summary>
            /// The built-in definition of GPT-5.4.
            /// </summary>
            public static readonly IModelInfo Gpt54 = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.4", "GPT-5.4",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);

            /// <summary>
            /// The built-in definition of GPT-5.4 pro.
            /// </summary>
            public static readonly IModelInfo Gpt54Pro = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.4-pro", "GPT-5.4 pro",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryPro);

            /// <summary>
            /// The built-in definition of GPT-5.5.
            /// </summary>
            public static readonly IModelInfo Gpt55 = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.5", "GPT-5.5",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Optional);
            /// <summary>
            /// The built-in definition of GPT-5.5 pro.
            /// </summary>
            public static readonly IModelInfo Gpt55Pro = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.5-pro", "GPT-5.5 pro",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryPro);

            /// <summary>
            /// The built-in definition of GPT-5.6 Luna.
            /// </summary>
            public static readonly IModelInfo Gpt56Luna = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.6-luna", "GPT-5.6 Luna",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            /// <summary>
            /// The built-in definition of GPT-5.6 Terra.
            /// </summary>
            public static readonly IModelInfo Gpt56Terra = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.6-terra", "GPT-5.6 Terra",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            /// <summary>
            /// The built-in definition of GPT-5.6 Sol.
            /// </summary>
            public static readonly IModelInfo Gpt56Sol = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-5.6-sol", "GPT-5.6 Sol",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            /// <summary>
            /// The built-in definition of GPT-6 Luna.
            /// </summary>
            public static readonly IModelInfo Gpt6Luna = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-6-luna", "GPT-6 Luna",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            /// <summary>
            /// The built-in definition of GPT-6.1 Terra.
            /// </summary>
            public static readonly IModelInfo Gpt61Terra = new ModelInfo(
                ModelPublishers.OpenAI,
                "gpt-6.1-terra", "GPT-6.1 Terra",
                128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.OptionalMax);

            /// <summary>
            /// The built-in definition of GPT-6.1 Sol.
            /// </summary>
            public static readonly IModelInfo Gpt61Sol = new ModelInfo(ModelPublishers.OpenAI, "gpt-6.1-sol", "GPT-6.1 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            /// <summary>
            /// The built-in definition of GPT-6.2 Sol.
            /// </summary>
            public static readonly IModelInfo Gpt62Sol = new ModelInfo(ModelPublishers.OpenAI, "gpt-6.2-sol", "GPT-6.2 Sol", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            /// <summary>
            /// The built-in definition of GPT-6.2 Astra.
            /// </summary>
            public static readonly IModelInfo Gpt62Astra = new ModelInfo(ModelPublishers.OpenAI, "gpt-6.2-astra", "GPT-6.2 Astra", 128000, 1050000,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.MandatoryMax);

            /// <summary>
            /// Gets all built-in OpenAI model definitions.
            /// </summary>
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
                Gpt61Sol,
                Gpt62Sol,
                Gpt62Astra
            ];
        }
    }
}
