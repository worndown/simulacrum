using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ModelRediscoveryTests
{
    [TestMethod]
    public async Task FirstDiscovery_RetriesAndCachesEmptyResultsIndependently()
    {
        using GgufTestFiles files = new();
        string chat = files.Model();
        string embedding = files.Embedding();
        string rank = files.Embedding("rank.gguf", pooling: 4);
        string sidecar = chat + ".simulacrum.json";
        File.WriteAllText(sidecar, "invalid");
        using IModelProvider provider = ModelProviderFactory.Default.CreateLLamaProvider(new() { ModelsDirectoryPath = files.DirectoryPath });
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync());
        File.Delete(sidecar);
        IReadOnlyList<ModelInfo> initial = await provider.GetModelsAsync();
        Assert.HasCount(3, initial);
        Assert.HasCount(1, initial.Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(1, initial.Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(1, initial.Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        File.Delete(chat);
        File.Delete(embedding);
        File.Delete(rank);
        Assert.AreSame(initial, await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> empty = await provider.GetModelsAsync(refresh: true);
        Assert.IsEmpty(empty);
        using LLamaModelProvider other = new(files.DirectoryPath);
        IReadOnlyList<ModelInfo> otherEmpty = await other.GetModelsAsync();
        Assert.IsEmpty(otherEmpty);
        Assert.AreNotSame(empty, otherEmpty);
        files.Model("added.gguf");
        Assert.AreSame(empty, await provider.GetModelsAsync());
        Assert.AreSame(otherEmpty, await other.GetModelsAsync());
        IReadOnlyList<ModelInfo> added = await other.GetModelsAsync(refresh: true);
        Assert.AreEqual("added", added.Single().Id);
        Assert.AreSame(empty, await provider.GetModelsAsync());
        Assert.HasCount(3, initial);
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
        ModelInfo previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        switch (change)
        {
            case "metadata": files.Model(name: "Changed model with a different length"); break;
            case "added-model": files.Model("added.gguf"); break;
            case "sidecar": File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"toolProfile":"generic-json"}"""); break;
        }

        Assert.AreSame(previous, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single());
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        if (change == "metadata")
        {
            Assert.StartsWith("Changed model", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Name);
        }

        if (change == "added-model")
        {
            Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        }

        if (change == "sidecar")
        {
            Assert.AreEqual("generic-json", ((LLamaModelOptions)(await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Properties!["llama.options"]).ToolProfile);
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
        Assert.AreEqual("model-bf16", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);

        string renamedPath = Path.Combine(files.DirectoryPath, "model-BF16.gguf");
        string intermediatePath = Path.Combine(files.DirectoryPath, "renaming.gguf");

        // Use an intermediate name so case-insensitive filesystems perform the rename.
        File.Move(path, intermediatePath);
        File.Move(intermediatePath, renamedPath);
        File.SetLastWriteTimeUtc(renamedPath, lastWriteUtc);
        Assert.AreEqual(length, new FileInfo(renamedPath).Length);
        Assert.AreEqual(lastWriteUtc, File.GetLastWriteTimeUtc(renamedPath));

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single();
        Assert.AreEqual("model-BF16", model.Id);
        Assert.AreEqual(renamedPath, model.Properties!["path"]);
    }
}
