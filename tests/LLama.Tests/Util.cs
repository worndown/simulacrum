namespace Llama.Tests
{
    using Microsoft.Extensions.AI;
    using Simulacrum.AI;
    using LLama;
    using LLama.Common;
    using LLama.Native;

    internal static class Util
    {
        public static IChatClient LoadModel(string modelId, int contextSize)
        {
            ConfigureLogging();
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama);
            IModelInfo? modelInfo = provider.SupportedModels.FirstOrDefault(x => string.Equals(x.Id, modelId, StringComparison.Ordinal));
            if (modelInfo is null)
            {
                throw new InvalidOperationException($"Could not find GGUF for model '{modelId}'.");
            }

            return provider.GetChatClient(modelInfo, contextSize, gpuLayerCount: -1);
        }

        public static LLamaWeights LoadVocabulary(string modelId)
        {
            ConfigureLogging();
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama);
            IModelInfo model = provider.SupportedModels.First(x => x.Id == modelId);
            return LLamaWeights.LoadFromFile(new ModelParams((string)model.Properties!["path"])
            {
                VocabOnly = true,
                GpuLayerCount = 0
            });
        }

        internal static void ConfigureLogging()
        {
            // Native model loading emits thousands of tensor/metadata log lines.
            // Retain native warnings and errors in test output.
            NativeLogConfig.llama_log_set((level, message) =>
            {
                if (level is LLamaLogLevel.Warning or LLamaLogLevel.Error)
                    Console.Error.Write(message);
            });
        }
    }
}
