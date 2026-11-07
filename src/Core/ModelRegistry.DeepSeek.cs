namespace Simulacrum.AI
{
    public partial class ModelRegistry
    {
        /// <summary>
        /// DeepSeek model definitions.
        /// </summary>
        public static class DeepSeek
        {
            public static readonly IModelInfo DeepSeek4Flash = new ModelInfo(
                ModelPublishers.DeepSeek,
                "deepseek-flash",
                "DeepSeek-V4.1-Flash",
                393216, 1048576,
                Features.Functions,
                Modalities.Text | Modalities.Image,
                Modalities.Text,
                reasoning: ReasoningCapabilities.DeepSeek4);

            public static readonly IModelInfo DeepSeek4Pro = new ModelInfo(
                ModelPublishers.DeepSeek,
                "deepseek-v4-pro", "DeepSeek-V4-Pro",
                393216, 1048576,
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
