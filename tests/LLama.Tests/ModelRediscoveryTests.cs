using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelRediscoveryTests
{
    [TestMethod]
    public async Task Discovery_IsExplicitAndIndependentEvenWhenDirectoryBecomesEmpty()
    {
        using GgufTestFiles files = new();
        string chat = files.Model();
        string embedding = files.Embedding();
        string rank = files.Embedding("rank.gguf", pooling: 4);
        string sidecar = chat + ".simulacrum.json";
        File.WriteAllText(sidecar, "invalid");
        using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new() { ModelsDirectoryPath = files.DirectoryPath });
        AssertEmpty(provider);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.RefreshModelsAsync());
        AssertEmpty(provider);
        File.Delete(sidecar);
        await provider.RefreshModelsAsync();
        using LLamaModelProvider other = new(files.DirectoryPath);
        AssertEmpty(other);

        File.Delete(chat);
        File.Delete(embedding);
        File.Delete(rank);
        Assert.HasCount(1, provider.SupportedModels);
        Assert.HasCount(1, provider.SupportedEmbeddingModels);
        Assert.HasCount(1, provider.SupportedRerankingModels);
        await provider.RefreshModelsAsync();
        AssertEmpty(provider);

        files.Model("added.gguf");
        await other.RefreshModelsAsync(CancellationToken.None);
        Assert.AreEqual("added", other.SupportedModels.Single().Id);
        AssertEmpty(provider);
    }

    private static void AssertEmpty(IModelProvider provider)
    {
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        Assert.IsEmpty(provider.SupportedRerankingModels);
    }

    [TestMethod]
    [DataRow("metadata")]
    [DataRow("added-model")]
    [DataRow("sidecar")]
    public async Task ChangedLocalInputs_AreVisibleOnlyAfterRefresh(string change)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        using LLamaModelProvider provider = files.Discover();
        IModelInfo previous = provider.SupportedModels.Single();
        switch (change)
        {
            case "metadata": files.Model(name: "Changed model with a different length"); break;
            case "added-model": files.Model("added.gguf"); break;
            case "sidecar": File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"toolProfile":"generic-json"}"""); break;
        }

        Assert.AreSame(previous, provider.SupportedModels.Single());
        await provider.RefreshModelsAsync(CancellationToken.None);
        if (change == "metadata")
        {
            Assert.StartsWith("Changed model", provider.SupportedModels.Single().Name);
        }

        if (change == "added-model")
        {
            Assert.HasCount(2, provider.SupportedModels);
        }

        if (change == "sidecar")
        {
            Assert.AreEqual("generic-json", ((LLamaModelOptions)provider.SupportedModels.Single().Properties!["llama.options"]).ToolProfile);
        }
    }

    [TestMethod]
    public async Task CaseOnlyModelRename_RefreshesIdAndPath()
    {
        using GgufTestFiles files = new();
        string path = files.Model("model-bf16.gguf");
        long length = new FileInfo(path).Length;
        DateTime lastWriteUtc = File.GetLastWriteTimeUtc(path);
        using LLamaModelProvider provider = files.Discover();
        Assert.AreEqual("model-bf16", provider.SupportedModels.Single().Id);

        string renamedPath = Path.Combine(files.DirectoryPath, "model-BF16.gguf");
        string intermediatePath = Path.Combine(files.DirectoryPath, "renaming.gguf");

        // Use an intermediate name so case-insensitive filesystems perform the rename.
        File.Move(path, intermediatePath);
        File.Move(intermediatePath, renamedPath);
        File.SetLastWriteTimeUtc(renamedPath, lastWriteUtc);
        Assert.AreEqual(length, new FileInfo(renamedPath).Length);
        Assert.AreEqual(lastWriteUtc, File.GetLastWriteTimeUtc(renamedPath));

        await provider.RefreshModelsAsync(CancellationToken.None);
        IModelInfo model = provider.SupportedModels.Single();
        Assert.AreEqual("model-BF16", model.Id);
        Assert.AreEqual(renamedPath, model.Properties!["path"]);
    }
}
