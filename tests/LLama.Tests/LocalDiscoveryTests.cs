using LLama.Native;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("NativeIntegration")]
public sealed class LocalDiscoveryTests
{
    [TestMethod]
    public async Task KnownModels_AreDiscoveredWithoutNativeInitialization()
    {
        bool llamaWasLoaded = NativeLibraryConfig.LLama.LibraryHasLoaded;
        bool mtmdWasLoaded = NativeLibraryConfig.Mtmd.LibraryHasLoaded;
        using IModelProvider provider = ModelProviderFactory.Default.CreateProvider(Provider.LLama);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        foreach ((string id, string label, bool functions) in new[]
                 {
                     ("Llama-3.1-8B-Instruct-BF16", "BF16", true),
                     ("Llama-3.2-3B-Instruct-BF16", "BF16", true),
                     ("Mistral-Small-24B-Instruct-2501-BF16", "BF16", false),
                     ("gpt-oss-20b-BF16", "MXFP4_MOE", true),
                     ("Qwen3.8-27B-BF16", "BF16", true)
                 })
        {
            IModelInfo model = (await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).Single(m => m.Id == id);
            Assert.EndsWith(" : " + label, model.Name);

            if (id.StartsWith("Qwen3.8-27B"))
            {
                // The qwen model has projector
                Assert.IsTrue(model.InputModality.HasFlag(Modalities.Text | Modalities.Pdf | Modalities.Image));
            }
            else
            {
                Assert.IsTrue(model.InputModality.HasFlag(Modalities.Text | Modalities.Pdf));
            }

            Assert.AreEqual(functions ? Features.Functions : Features.None, model.Features);
            Assert.AreEqual(LLamaVerificationStatus.Unverified, ((LLamaCapabilityReport)model.Properties!["llama.capabilities"]).Functions.Verification);
            Console.WriteLine($"{model.Id} | {model.Name} | context={model.ContextLength} | {model.Properties!["path"]}");
        }

        Assert.IsTrue((await provider.GetModelsAsync()).Where(model => (model.Operations & ModelOperations.Chat) != 0).All(m => (string)m.Properties!["arch"] != "clip"));
        Assert.AreEqual(llamaWasLoaded, NativeLibraryConfig.LLama.LibraryHasLoaded);
        Assert.AreEqual(mtmdWasLoaded, NativeLibraryConfig.Mtmd.LibraryHasLoaded);
        Console.WriteLine($"Native initialized before/after discovery: llama.cpp={llamaWasLoaded}, MTMD={mtmdWasLoaded} (unchanged).");
    }
}