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
    public async Task UniquePair_ResolvesProjectorOnDiscovery(ModelOperations operation, bool disabled)
    {
        using GgufTestFiles files = new();
        string path = WriteModel(files, operation);
        string projector = files.Projector();
        File.WriteAllText(path + ".simulacrum.json", $$"""{"schemaVersion":1,"enableVision":{{(!disabled).ToString().ToLowerInvariant()}}}""");
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = Models(provider).Single();
        Assert.IsTrue(model.Supports(operation) == true);
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.AreEqual(!disabled, Options(model).EnableVision);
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
        using LLamaModelProvider provider = new(files.DirectoryPath);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(2, Models(provider).ToArray());
        foreach (ModelInfo model in Models(provider)) Assert.IsNull(Options(model).ProjectorPath);

        foreach (string path in new[] { one, two })
            File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"projectorPath":"projector.gguf"}""");
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        foreach (ModelInfo model in Models(provider)) Assert.AreEqual(projector, Options(model).ProjectorPath);
    }

    [TestMethod]
    [DataRow(ModelOperations.Chat)]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public async Task ExternalProjectorChange_FailedRefreshPreservesSnapshot(ModelOperations operation)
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
        using LLamaModelProvider provider = new(options);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo previous = Models(provider).Single();
        external.Projector(vision: false);
        File.SetLastWriteTimeUtc(projector, DateTime.UtcNow.AddSeconds(10));

        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.AreSame(previous, Models(provider).Single());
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
        ModelInfo model = new ModelInfo("reranker")
        {
            Publisher = "Test",
            Name = "Reranker",
            ContextLength = 4096,
            Properties = new Dictionary<string, object>
            {
                ["llama.options"] = new LLamaModelOptions
                {
                    ProjectorPath = scenario == "required" ? null : scenario == "missing" ? path + ".missing" : path,
                    EnableVision = true
                }
            },
            Capabilities = new ModelCapabilities { Reranking = true, Functions = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Scalar,
            Reasoning = ReasoningCapabilities.None
        };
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

    private static IEnumerable<ModelInfo> Models(LLamaModelProvider provider) =>
        provider.GetModelsAsync().GetAwaiter().GetResult();

    private static LLamaModelOptions Options(ModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];
}
