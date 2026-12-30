namespace Simulacrum.AI.Core;

/// <summary>
/// Provides built-in model definitions grouped by publisher.
/// </summary>
public partial class ModelRegistry
{
    /// <summary>
    /// Google model definitions.
    /// </summary>
    public static class Google
    {
        /// <summary>
        /// The built-in definition of gemini-embedding-001.
        /// </summary>
        public static readonly ModelInfo GeminiEmbedding001 = new ModelInfo("gemini-embedding-001")
        {
            Publisher = ModelPublishers.Google,
            Name = "Gemini Embedding 001",
            ContextLength = 2048,
            Capabilities = new ModelCapabilities { Embeddings = true, Functions = false },
            Embedding = new EmbeddingModelDetails { DefaultDimensions = 3072, SupportsDimensionReduction = true },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Vector,
            Reasoning = ReasoningCapabilities.None
        };

        /// <summary>
        /// The built-in definition of Gemini 3.8 Flash.
        /// </summary>
        public static readonly ModelInfo Gemini38Flash = new ModelInfo("gemini-3.8-flash")
        {
            Publisher = ModelPublishers.Google,
            Name = "Gemini 3.8 Flash",
            MaxOutputTokens = 65536,
            ContextLength = 1048576,
            InputModality = Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Gemini4,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Gemini 4 Hydrogen.
        /// </summary>
        public static readonly ModelInfo Gemini4Hydrogen = new ModelInfo("gemini-4-hydrogen")
        {
            Publisher = ModelPublishers.Google,
            Name = "Gemini 4 Hydrogen",
            MaxOutputTokens = 65536,
            ContextLength = 1048576,
            InputModality = Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Gemini4,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Gemini 4 Neon.
        /// </summary>
        public static readonly ModelInfo Gemini4Neon = new ModelInfo("gemini-4-neon")
        {
            Publisher = ModelPublishers.Google,
            Name = "Gemini 4 Neon",
            MaxOutputTokens = 65536,
            ContextLength = 1048576,
            InputModality = Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Gemini4,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// The built-in definition of Gemini 4 Carbon.
        /// </summary>
        public static readonly ModelInfo Gemini4Carbon = new ModelInfo("gemini-4-carbon")
        {
            Publisher = ModelPublishers.Google,
            Name = "Gemini 4 Carbon",
            MaxOutputTokens = 65536,
            ContextLength = 1048576,
            InputModality = Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            OutputModality = Modalities.Text,
            Reasoning = ReasoningCapabilities.Gemini4,
            Capabilities = new ModelCapabilities { Chat = true, Functions = true }
        };

        /// <summary>
        /// Gets all built-in Google embedding model definitions.
        /// </summary>
        public static IReadOnlyList<ModelInfo> AllEmbeddingModels =>
        [
            GeminiEmbedding001
        ];

        /// <summary>
        /// Gets all built-in Google chat model definitions.
        /// </summary>
        public static IReadOnlyList<ModelInfo> AllModels =>
        [
            Gemini38Flash,
            Gemini4Hydrogen,
            Gemini4Neon,
            Gemini4Carbon
        ];
    }
}
