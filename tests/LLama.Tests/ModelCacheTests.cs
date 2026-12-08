using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core.Tests.Utilities;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelCacheTests
{
    [TestMethod]
    public void WarmCreation_RestoresDiscoveryWithoutReadingGguf()
    {
        using GgufTestFiles files = new();
        using ModelCacheTestDirectory cache = new();
        string model = files.Model();
        files.Projector();
        LLamaProviderOptions options = new()
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = "generic-json" } }
        };
        using LLamaProvider first = new(options, cache.Path);
        Assert.HasCount(1, Directory.GetFiles(cache.Path, "llama-*.models.json"));

        // A metadata read would fail while this handle denies access.
        using FileStream locked = new(model, FileMode.Open, FileAccess.Read, FileShare.None);
        using LLamaProvider second = new(options, cache.Path);
        IModelInfo restored = second.SupportedModels.Single();
        Assert.AreEqual(first.SupportedModels.Single().Name, restored.Name);
        Assert.AreEqual(model, restored.Properties!["path"]);
        Assert.IsInstanceOfType<LLamaModelOptions>(restored.Properties["llama.options"]);
        Assert.IsInstanceOfType<LLamaInputOptions>(restored.Properties["llama.input_options"]);
        LLamaCapabilityReport report = (LLamaCapabilityReport)restored.Properties["llama.capabilities"];
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
        Assert.AreEqual("generic-json", ((LLamaModelOptions)restored.Properties["llama.options"]).ToolProfile);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IModelInfo>)second.SupportedModels).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)restored.Properties).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<LLamaCapabilityEvidence>)report.Text.Evidence).Clear());
    }

    [TestMethod]
    [DataRow("metadata")]
    [DataRow("added-model")]
    [DataRow("sidecar")]
    public void ChangedLocalInputs_TriggerRediscovery(string change)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        using LLamaProvider first = new(files.DirectoryPath, files.CacheDirectory);
        switch (change)
        {
            case "metadata": files.Model(name: "Changed model with a different length"); break;
            case "added-model": files.Model("added.gguf"); break;
            case "sidecar": File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"toolProfile":"generic-json"}"""); break;
        }

        using LLamaProvider second = new(files.DirectoryPath, files.CacheDirectory);
        if (change == "metadata")
        {
            Assert.StartsWith("Changed model", second.SupportedModels.Single().Name);
        }

        if (change == "added-model")
        {
            Assert.HasCount(2, second.SupportedModels);
        }

        if (change == "sidecar")
        {
            Assert.AreEqual("generic-json", ((LLamaModelOptions)second.SupportedModels.Single().Properties!["llama.options"]).ToolProfile);
        }
    }

    [TestMethod]
    public void CaseOnlyModelRename_RefreshesCachedIdAndPath()
    {
        using GgufTestFiles files = new();
        string path = files.Model("model-bf16.gguf");
        long length = new FileInfo(path).Length;
        DateTime lastWriteUtc = File.GetLastWriteTimeUtc(path);
        using (LLamaProvider first = new(files.DirectoryPath, files.CacheDirectory))
        {
            Assert.AreEqual("model-bf16", first.SupportedModels.Single().Id);
        }

        string renamedPath = Path.Combine(files.DirectoryPath, "model-BF16.gguf");
        string intermediatePath = Path.Combine(files.DirectoryPath, "renaming.gguf");

        // Use an intermediate name so case-insensitive filesystems perform the rename.
        File.Move(path, intermediatePath);
        File.Move(intermediatePath, renamedPath);
        File.SetLastWriteTimeUtc(renamedPath, lastWriteUtc);
        Assert.AreEqual(length, new FileInfo(renamedPath).Length);
        Assert.AreEqual(lastWriteUtc, File.GetLastWriteTimeUtc(renamedPath));

        using (LLamaProvider second = new(files.DirectoryPath, files.CacheDirectory))
        {
            IModelInfo model = second.SupportedModels.Single();
            Assert.AreEqual("model-BF16", model.Id);
            Assert.AreEqual(renamedPath, model.Properties!["path"]);
        }

        // The refreshed casing must also survive a warm load without reading the GGUF.
        using FileStream locked = new(renamedPath, FileMode.Open, FileAccess.Read, FileShare.None);
        using LLamaProvider restored = new(files.DirectoryPath, files.CacheDirectory);
        Assert.AreEqual("model-BF16", restored.SupportedModels.Single().Id);
        Assert.AreEqual(renamedPath, restored.SupportedModels.Single().Properties!["path"]);
    }

    [TestMethod]
    public void RemovedModels_FailCreationAndPreserveCache()
    {
        using GgufTestFiles files = new();
        using ModelCacheTestDirectory cache = new();
        string path = files.Model();
        using LLamaProvider first = new(files.DirectoryPath, cache.Path);
        string file = Directory.GetFiles(cache.Path).Single();
        string previous = File.ReadAllText(file);
        File.Delete(path);
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(files.DirectoryPath, cache.Path));
        Assert.AreEqual(previous, File.ReadAllText(file));
    }

    [TestMethod]
    public void ChangedExternalProjector_InvalidatesCache()
    {
        using GgufTestFiles models = new();
        using GgufTestFiles projectors = new();
        models.Model();
        models.Embedding();
        string projector = projectors.Projector();
        LLamaProviderOptions options = new()
        {
            ModelsDirectoryPath = models.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ProjectorPath = projector } }
        };
        using LLamaProvider first = new(options, models.CacheDirectory);
        string cachePath = Directory.GetFiles(models.CacheDirectory, "*.models.json").Single();
        string previous = File.ReadAllText(cachePath);
        projectors.Projector(vision: false);
        File.SetLastWriteTimeUtc(projector, DateTime.UtcNow.AddSeconds(10));
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(options, models.CacheDirectory));
        Assert.AreEqual(previous, File.ReadAllText(cachePath));
        Assert.HasCount(1, first.SupportedModels);
        Assert.HasCount(1, first.SupportedEmbeddingModels);
    }

    [TestMethod]
    public void DifferentDirectoriesAndOptions_UseIndependentCaches()
    {
        using GgufTestFiles one = new();
        using GgufTestFiles two = new();
        using ModelCacheTestDirectory cache = new();
        one.Model(name: "One");
        two.Model(name: "Two");
        using LLamaProvider first = new(one.DirectoryPath, cache.Path);
        using LLamaProvider second = new(two.DirectoryPath, cache.Path);
        using LLamaProvider overridden = new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = one.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = "generic-json" } }
        }, cache.Path);
        Assert.HasCount(3, Directory.GetFiles(cache.Path, "llama-*.models.json"));
        Assert.StartsWith("Two", second.SupportedModels.Single().Name);
        Assert.AreEqual("generic-json", ((LLamaModelOptions)overridden.SupportedModels.Single().Properties!["llama.options"]).ToolProfile);
    }

    [TestMethod]
    public void InvalidOverrides_CannotReuseValidCache()
    {
        using GgufTestFiles files = new();
        files.Model();
        LLamaProviderOptions options = new()
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = "none" } }
        };
        using LLamaProvider first = new(options, files.CacheDirectory);
        LLamaProviderOptions invalid = options with
        {
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { ["model.gguf"] = new() { ToolProfile = "none", ProjectorPath = "" } }
        };
        Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(invalid, files.CacheDirectory));
    }

    [TestMethod]
    public void RuntimeVerifiedCapabilities_AreNotPersisted()
    {
        using GgufTestFiles files = new();
        string modelPath = files.Model();
        string embedding = files.Embedding(outputDimensions: 384);
        LLamaProviderOptions options = new() { ModelsDirectoryPath = files.DirectoryPath };
        using LLamaProvider first = new(options, (model, context, layers) => new LLamaChatClient(
            LLamaModelCapabilities.VerifyText(model, new LLamaLoadedModelChecks(new Dictionary<string, string> { ["general.architecture"] = "llama" },
                8192, false, true, false, true)), context, _ => new ScriptedBackend()), files.CacheDirectory);
        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        string previous = File.ReadAllText(cachePath);
        using IChatClient client = first.GetChatClient(first.SupportedModels.Single(), 2048);
        Assert.AreEqual(LLamaVerificationStatus.Verified, ((LLamaCapabilityReport)first.SupportedModels.Single().Properties!["llama.capabilities"]).Text.Verification);
        Assert.AreEqual(previous, File.ReadAllText(cachePath));
        using FileStream lockedModel = new(modelPath, FileMode.Open, FileAccess.Read, FileShare.None);
        using FileStream lockedEmbedding = new(embedding, FileMode.Open, FileAccess.Read, FileShare.None);
        using LLamaProvider second = new(options, files.CacheDirectory);
        Assert.AreEqual(4096, second.SupportedModels.Single().ContextLength);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, ((LLamaCapabilityReport)second.SupportedModels.Single().Properties!["llama.capabilities"]).Text.Verification);
        Assert.AreEqual(384, second.SupportedEmbeddingModels.Single().DefaultDimensions);
        Assert.AreEqual(ModelOperations.Embeddings, ((LLamaModelOptions)second.SupportedEmbeddingModels.Single().Properties!["llama.options"]).Operations);
        Assert.AreEqual(previous, File.ReadAllText(cachePath));
    }
}
