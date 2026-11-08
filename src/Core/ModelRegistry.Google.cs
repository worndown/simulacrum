namespace Simulacrum.AI
{
    public partial class ModelRegistry
    {
        /// <summary>
        /// Google model definitions.
        /// </summary>
        public static class Google
        {
            public static readonly IModelInfo Gemini38Flash = new ModelInfo(
                ModelPublishers.Google,
                "gemini-3.8-flash", "Gemini 3.8 Flash",
                65536, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image | Modalities.Audio | Modalities.Video | Modalities.Pdf,
                Modalities.Text,
                reasoning: ReasoningCapabilities.Gemini4);

            public static readonly IModelInfo Gemini4Argon = new ModelInfo(
                ModelPublishers.Google,
                "gemini-4-argon", "Gemini 4 Argon",
                65536, 1048576,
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
    }
}
