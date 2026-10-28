namespace Llama.Tests
{
    using Microsoft.Extensions.AI;
    using Simulacrum.AI;

    internal static class Util
    {
        public static IChatClient LoadModel(string modelId, int contextSize)
        {
            using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama);
            IModelInfo? modelInfo = provider.SupportedModels.FirstOrDefault(x => string.Equals(x.Id, modelId, StringComparison.Ordinal));
            if (modelInfo is null)
            {
                throw new InvalidOperationException($"Could not find GGUF for model '{modelId}'.");
            }

            return provider.GetChatClient(modelInfo, contextSize);
        }
    }
}
