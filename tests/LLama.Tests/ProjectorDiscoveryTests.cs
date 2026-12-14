using System.Text.Json.Nodes;
using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class ProjectorDiscoveryTests
{
    [TestMethod]
    [DataRow(ModelOperations.Chat, false)]
    [DataRow(ModelOperations.Chat, true)]
    [DataRow(ModelOperations.Embeddings, false)]
    [DataRow(ModelOperations.Embeddings, true)]
    [DataRow(ModelOperations.Reranking, false)]
    [DataRow(ModelOperations.Reranking, true)]
    public void UniquePair_ResolvesProjectorOnColdAndWarmDiscovery(ModelOperations operation, bool disabled)
    {
        using GgufTestFiles files = new();
        string path = WriteModel(files, operation);
        string projector = files.Projector();
        File.WriteAllText(path + ".simulacrum.json", $$"""{"schemaVersion":1,"enableVision":{{(!disabled).ToString().ToLowerInvariant()}}}""");
        using LLamaProvider cold = new(files.DirectoryPath, files.CacheDirectory);
        Assert.AreEqual(projector, Options(Models(cold).Single()).ProjectorPath);

        using FileStream modelLock = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
        using FileStream projectorLock = new(projector, FileMode.Open, FileAccess.Read, FileShare.None);
        using FileStream sidecarLock = new(path + ".simulacrum.json", FileMode.Open, FileAccess.Read, FileShare.None);
        using LLamaProvider warm = new(files.DirectoryPath, files.CacheDirectory);
        IModelInfo restored = Models(warm).Single();
        Assert.AreEqual(operation, restored.Operations);
        Assert.AreEqual(projector, Options(restored).ProjectorPath);
        Assert.AreEqual(!disabled, Options(restored).EnableVision);
    }

    [TestMethod]
    [DataRow(ModelOperations.Chat, ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Chat, ModelOperations.Reranking)]
    [DataRow(ModelOperations.Embeddings, ModelOperations.Reranking)]
    public async Task MixedDirectory_RequiresExplicitProjectorForEachModel(ModelOperations first, ModelOperations second)
    {
        using GgufTestFiles files = new();
        string one = WriteModel(files, first, "one.gguf");
        string two = WriteModel(files, second, "two.gguf");
        string projector = files.Projector();
        using LLamaProvider provider = new(files.DirectoryPath, files.CacheDirectory);
        Assert.HasCount(2, Models(provider).ToArray());
        foreach (IModelInfo model in Models(provider)) Assert.IsNull(Options(model).ProjectorPath);

        foreach (string path in new[] { one, two })
            File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"projectorPath":"projector.gguf"}""");
        await provider.RefreshModelsAsync(CancellationToken.None);
        foreach (IModelInfo model in Models(provider)) Assert.AreEqual(projector, Options(model).ProjectorPath);
    }

    [TestMethod]
    public void Version6Snapshot_RediscoversOmittedRerankingProjector()
    {
        using GgufTestFiles files = new();
        WriteModel(files, ModelOperations.Reranking);
        string projector = files.Projector();
        using LLamaProvider cold = new(files.DirectoryPath, files.CacheDirectory);
        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        envelope["payload"]!["version"] = 6;
        JsonObject configuration = envelope["payload"]!["models"]!.AsArray().Single()!["configuration"]!.AsObject();
        configuration.Remove("projector");
        configuration.Remove("projectorSource");
        configuration["options"]!.AsObject().Remove("projectorPath");
        File.WriteAllText(cachePath, envelope.ToJsonString());

        using LLamaProvider restored = new(files.DirectoryPath, files.CacheDirectory);
        Assert.AreEqual(projector, Options(restored.SupportedRerankingModels.Single()).ProjectorPath);
        Assert.AreEqual(7, JsonNode.Parse(File.ReadAllText(cachePath))!["payload"]!["version"]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow(ModelOperations.Chat)]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public async Task ExternalProjectorChange_InvalidatesCacheAndPreservesFailedRefresh(ModelOperations operation)
    {
        using GgufTestFiles files = new();
        using GgufTestFiles external = new();
        string path = WriteModel(files, operation);
        string projector = external.Projector();
        LLamaProviderOptions options = new()
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions> { [path] = new() { ProjectorPath = projector } }
        };
        using LLamaProvider provider = new(options, files.CacheDirectory);
        IModelInfo previous = Models(provider).Single();
        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        string cache = File.ReadAllText(cachePath);
        external.Projector(vision: false);
        File.SetLastWriteTimeUtc(projector, DateTime.UtcNow.AddSeconds(10));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.RefreshModelsAsync(CancellationToken.None));
        Assert.AreSame(previous, Models(provider).Single());
        Assert.AreEqual(cache, File.ReadAllText(cachePath));
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => new LLamaProvider(options, files.CacheDirectory));
        Assert.Contains(projector, error.Message);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("required")]
    [DataRow("unsupported")]
    public void RerankingProjectorLoadFailures_UseProviderExceptionsAndReleaseRejectedProjector(string scenario)
    {
        using GgufTestFiles files = new();
        string path = files.Projector();
        IModelInfo model = new RerankingModelInfo("Test", "reranker", "Reranker", 4096,
            new Dictionary<string, object>
            {
                ["llama.options"] = new LLamaModelOptions
                {
                    ProjectorPath = scenario == "required" ? null : scenario == "missing" ? path + ".missing" : path,
                    EnableVision = true
                }
            });
        ScriptedProjector projector = new() { SupportsVision = false };
        SimulacrumException error = Assert.ThrowsExactly<SimulacrumException>(() => LLamaProjector.Load(model, _ => projector));
        Assert.AreEqual(Provider.LLama, error.Provider);
        Assert.Contains("projectorPath", error.Message);
        Assert.AreEqual(scenario == "unsupported" ? 1 : 0, projector.DisposeCalls);
    }

    private static string WriteModel(GgufTestFiles files, ModelOperations operation, string path = "model.gguf") => operation switch
    {
        ModelOperations.Chat => files.Model(path),
        ModelOperations.Embeddings => files.Embedding(path),
        ModelOperations.Reranking => files.Embedding(path, pooling: 4),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static IEnumerable<IModelInfo> Models(LLamaProvider provider) =>
        provider.SupportedModels.Concat(provider.SupportedEmbeddingModels).Concat(provider.SupportedRerankingModels);

    private static LLamaModelOptions Options(IModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];
}
