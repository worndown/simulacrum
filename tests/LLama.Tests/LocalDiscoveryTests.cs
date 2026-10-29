using LLama.Native;
using Simulacrum.AI;

namespace Llama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class LocalDiscoveryTests
{
    [TestMethod]
    public void KnownLocalModelsRemainDiscoverableWithoutInitializingNativeLibraries()
    {
        bool llamaWasLoaded = NativeLibraryConfig.LLama.LibraryHasLoaded;
        bool mtmdWasLoaded = NativeLibraryConfig.Mtmd.LibraryHasLoaded;
        using IAIProvider provider = AIProviderFactory.Default.CreateProvider(Provider.LLama);
        foreach ((string id, string label) in new[]
        {
            ("Llama-3.1-8B-Instruct-bf16", "BF16"), ("Llama-3.2-3B-Instruct-bf16", "BF16"),
            ("Mistral-Small-24B-Instruct-2501-bf16", "BF16"), ("gpt-oss-20b-bf16", "MXFP4_MOE"), ("Qwen3.8-27B-Q8_0", "Q8_0")
        })
        {
            IModelInfo model = provider.SupportedModels.Single(m => m.Id == id);
            Assert.EndsWith(" : " + label, model.Name);
            Assert.AreEqual(Modalities.Text | Modalities.Pdf, model.InputModality);
            Assert.AreEqual(Features.None, model.Features);
            Console.WriteLine($"{model.Id} | {model.Name} | context={model.ContextLength} | {model.Properties!["path"]}");
        }
        Assert.IsTrue(provider.SupportedModels.All(m => (string)m.Properties!["arch"] != "clip"));
        Assert.AreEqual(llamaWasLoaded, NativeLibraryConfig.LLama.LibraryHasLoaded);
        Assert.AreEqual(mtmdWasLoaded, NativeLibraryConfig.Mtmd.LibraryHasLoaded);
        Console.WriteLine($"Native initialized before/after discovery: llama.cpp={llamaWasLoaded}, MTMD={mtmdWasLoaded} (unchanged).");
    }
}
