namespace Simulacrum.AI.Core;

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
        #region Embedding models

        /// <summary>
        /// The built-in definition of text-embedding-ada-002.
        /// </summary>
        public static readonly ModelInfo TextEmbeddingAda002 = new ModelInfo("text-embedding-ada-002")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "Text Embedding Ada 002",
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1536, SupportsDimensionReduction = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        /// <summary>
        /// The built-in definition of text-embedding-3-small.
        /// </summary>
        public static readonly ModelInfo TextEmbedding3Small = new ModelInfo("text-embedding-3-small")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "Text Embedding 3 Small",
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 1536, SupportsDimensionReduction = true },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        /// <summary>
        /// The built-in definition of text-embedding-3-large.
        /// </summary>
        public static readonly ModelInfo TextEmbedding3Large = new ModelInfo("text-embedding-3-large")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "Text Embedding 3 Large",
            ContextLength = 8192,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 3072, SupportsDimensionReduction = true },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        #endregion

        /// <summary>
        /// The built-in definition of GPT-5.4 nano.
        /// </summary>
        public static readonly ModelInfo Gpt54Nano = new ModelInfo("gpt-5.4-nano")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.4 nano",
            MaxOutputTokens = 128000,
            ContextLength = 400000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Optional,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.4 mini.
        /// </summary>
        public static readonly ModelInfo Gpt54Mini = new ModelInfo("gpt-5.4-mini")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.4 mini",
            MaxOutputTokens = 128000,
            ContextLength = 400000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Optional,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.4.
        /// </summary>
        public static readonly ModelInfo Gpt54 = new ModelInfo("gpt-5.4")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.4",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Optional,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.4 pro.
        /// </summary>
        public static readonly ModelInfo Gpt54Pro = new ModelInfo("gpt-5.4-pro")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.4 pro",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryPro,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.5.
        /// </summary>
        public static readonly ModelInfo Gpt55 = new ModelInfo("gpt-5.5")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.5",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Optional,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.5 pro.
        /// </summary>
        public static readonly ModelInfo Gpt55Pro = new ModelInfo("gpt-5.5-pro")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.5 pro",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryPro,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.6 Luna.
        /// </summary>
        public static readonly ModelInfo Gpt56Luna = new ModelInfo("gpt-5.6-luna")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.6 Luna",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.6 Terra.
        /// </summary>
        public static readonly ModelInfo Gpt56Terra = new ModelInfo("gpt-5.6-terra")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.6 Terra",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-5.6 Sol.
        /// </summary>
        public static readonly ModelInfo Gpt56Sol = new ModelInfo("gpt-5.6-sol")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-5.6 Sol",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-6 Luna.
        /// </summary>
        public static readonly ModelInfo Gpt6Luna = new ModelInfo("gpt-6-luna")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-6 Luna",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-6.1 Terra.
        /// </summary>
        public static readonly ModelInfo Gpt61Terra = new ModelInfo("gpt-6.1-terra")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-6.1 Terra",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.OptionalMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-6.1 Sol.
        /// </summary>
        public static readonly ModelInfo Gpt61Sol = new ModelInfo("gpt-6.1-sol")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-6.1 Sol",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-6.2 Sol.
        /// </summary>
        public static readonly ModelInfo Gpt62Sol = new ModelInfo("gpt-6.2-sol")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-6.2 Sol",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-6.2 Astra.
        /// </summary>
        public static readonly ModelInfo Gpt62Astra = new ModelInfo("gpt-6.2-astra")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-6.2 Astra",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of GPT-6.3 Astra.
        /// </summary>
        public static readonly ModelInfo Gpt63Astra = new ModelInfo("gpt-6.3-astra")
        {
            Publisher = ModelPublishers.OpenAI,
            Name = "GPT-6.3 Astra",
            MaxOutputTokens = 128000,
            ContextLength = 1050000,
            InputModality = Modalities.Text | Modalities.Image | Modalities.Audio,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.MandatoryMax,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// Gets all built-in OpenAI embedding model definitions.
        /// </summary>
        public static IReadOnlyList<ModelInfo> AllEmbeddingModels =>
        [
            TextEmbeddingAda002,
            TextEmbedding3Small,
            TextEmbedding3Large
        ];

        /// <summary>
        /// Gets all built-in OpenAI chat model definitions.
        /// </summary>
        public static IReadOnlyList<ModelInfo> AllModels =>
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
            Gpt62Astra,
            Gpt63Astra
        ];
    }
}
