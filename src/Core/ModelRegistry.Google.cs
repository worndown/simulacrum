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
        public static readonly IEmbeddingModelInfo GeminiEmbedding001 = new EmbeddingModelInfo(
            ModelPublishers.Google,
            "gemini-embedding-001", "Gemini Embedding 001",
            2048, 3072, supportsDimensionReduction: true);

        /// <summary>
        /// The built-in definition of Gemini 3.8 Flash.
        /// </summary>
        public static readonly IModelInfo Gemini38Flash = new ModelInfo(
            ModelPublishers.Google,
            "gemini-3.8-flash", "Gemini 3.8 Flash",
            65536, 1048576,
            Features.Functions,
            Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            Modalities.Text,
            reasoning: ReasoningCapabilities.Gemini4);

        /// <summary>
        /// The built-in definition of Gemini 4 Hydrogen.
        /// </summary>
        public static readonly IModelInfo Gemini4Hydrogen = new ModelInfo(
            ModelPublishers.Google,
            "gemini-4-hydrogen", "Gemini 4 Hydrogen",
            65536, 1048576,
            Features.Functions,
            Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            Modalities.Text,
            reasoning: ReasoningCapabilities.Gemini4);

        /// <summary>
        /// The built-in definition of Gemini 4 Neon.
        /// </summary>
        public static readonly IModelInfo Gemini4Neon = new ModelInfo(
            ModelPublishers.Google,
            "gemini-4-neon", "Gemini 4 Neon",
            65536, 1048576,
            Features.Functions,
            Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            Modalities.Text,
            reasoning: ReasoningCapabilities.Gemini4);

        /// <summary>
        /// The built-in definition of Gemini 4 Carbon.
        /// </summary>
        public static readonly IModelInfo Gemini4Carbon = new ModelInfo(
            ModelPublishers.Google,
            "gemini-4-carbon", "Gemini 4 Carbon",
            65536, 1048576,
            Features.Functions,
            Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
            Modalities.Text,
            reasoning: ReasoningCapabilities.Gemini4);

        /// <summary>
        /// Gets all built-in Google embedding model definitions.
        /// </summary>
        public static IReadOnlyList<IEmbeddingModelInfo> AllEmbeddingModels =>
        [
            GeminiEmbedding001
        ];

        /// <summary>
        /// Gets all built-in Google chat model definitions.
        /// </summary>
        public static IReadOnlyList<IModelInfo> AllModels =>
        [
            Gemini38Flash,
            Gemini4Hydrogen,
            Gemini4Neon,
            Gemini4Carbon
        ];
    }
}
