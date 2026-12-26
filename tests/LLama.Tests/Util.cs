using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.AI;

namespace Simulacrum.AI.LLama.Tests;

internal static class Util
{
    public static IChatClient LoadModel(string modelId, int contextSize)
    {
        ConfigureLogging();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        provider.GetModelsAsync(refresh: true).GetAwaiter().GetResult();
        IModelInfo? modelInfo = provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => (model.Operations & ModelOperations.Chat) != 0).FirstOrDefault(x => string.Equals(x.Id, modelId, StringComparison.Ordinal));
        if (modelInfo is null)
        {
            throw new InvalidOperationException($"Could not find GGUF for model '{modelId}'.");
        }

        return provider.GetChatClient(modelInfo, contextSize, gpuLayerCount: -1);
    }

    public static LLamaWeights LoadVocabulary(string modelId)
    {
        ConfigureLogging();
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        provider.GetModelsAsync(refresh: true).GetAwaiter().GetResult();
        IModelInfo model = provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => (model.Operations & ModelOperations.Chat) != 0).First(x => x.Id == modelId);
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
            {
                Console.Error.Write(message);
            }
        });
    }
}