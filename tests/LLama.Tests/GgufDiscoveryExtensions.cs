using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

internal static class GgufDiscoveryExtensions
{
    internal static LLamaModelProvider Discover(this GgufTestFiles files, LLamaModelOptions? modelOptions = null, string path = "model.gguf")
    {
        LLamaModelProvider provider = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = modelOptions is null ? new Dictionary<string, LLamaModelOptions>() : new() { [path] = modelOptions }
        }, (_, _, _) => throw new AssertFailedException("Metadata discovery must not create a native chat client."));

        // Local discovery completes synchronously without loading native weights.
        provider.RefreshModelsAsync(CancellationToken.None).GetAwaiter().GetResult();
        return provider;
    }
}
