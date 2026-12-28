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
        Assert.IsTrue(model.Supports(operation));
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
    [DataRow(ModelOperations.Chat)]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public void ProjectorLoadFailures_UseStandardExceptionsAndReleaseRejectedProjector(ModelOperations operation)
    {
        using GgufTestFiles files = new();
        string path = files.Projector();
        foreach (string scenario in new[] { "missing", "required", "empty", "whitespace", "unsupported", "load-failure" })
        {
            LLamaModelOptions options = new()
            {
                ProjectorPath = scenario switch
                {
                    "required" => null,
                    "missing" => path + ".missing",
                    "empty" => "",
                    "whitespace" => " \t ",
                    _ => path
                },
                EnableVision = true
            };
            ModelInfo model = ProjectorModel(operation, options);
            ScriptedProjector projector = new() { SupportsVision = scenario != "unsupported" };
            InvalidDataException loadFailure = new("incompatible projector");
            int loads = 0;
            Action load = () => LLamaProjector.Load(model, _ =>
            {
                loads++;
                return scenario == "load-failure" ? throw loadFailure : projector;
            });

            Exception error = scenario switch
            {
                "missing" => Assert.ThrowsExactly<FileNotFoundException>(load),
                "unsupported" => Assert.ThrowsExactly<NotSupportedException>(load),
                "load-failure" => Assert.ThrowsExactly<InvalidOperationException>(load),
                _ => Assert.ThrowsExactly<ArgumentException>(load)
            };
            Assert.Contains(model.Id, error.Message);
            Assert.Contains("projectorPath", error.Message);
            if (error is ArgumentException argument) Assert.AreEqual("model", argument.ParamName);
            if (error is FileNotFoundException missing) Assert.AreEqual(options.ProjectorPath, missing.FileName);
            if (scenario == "load-failure") Assert.AreSame(loadFailure, error.InnerException);
            if (scenario is "missing" or "unsupported" or "load-failure")
            {
                Assert.Contains(options.ProjectorPath!, error.Message);
                Assert.Contains("matching model/projector pair", error.Message);
            }
            Assert.AreEqual(scenario is "unsupported" or "load-failure" ? 1 : 0, loads);
            Assert.AreEqual(scenario == "unsupported" ? 1 : 0, projector.DisposeCalls);
        }
    }

    [TestMethod]
    [DataRow(ModelOperations.Chat)]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public void ProjectorLoader_PropagatesFileSupportAndCancellationFailures(ModelOperations operation)
    {
        using GgufTestFiles files = new();
        string path = files.Projector();
        ModelInfo model = ProjectorModel(operation, new() { ProjectorPath = path });
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        FileNotFoundException missing = new("Projector disappeared during loading.", path);
        NotSupportedException unsupported = new("Unsupported native projector.");
        OperationCanceledException canceled = new(cancellation.Token);

        Assert.AreSame(missing, Assert.ThrowsExactly<FileNotFoundException>(() => LLamaProjector.Load(model, _ => throw missing)));
        Assert.AreSame(unsupported, Assert.ThrowsExactly<NotSupportedException>(() => LLamaProjector.Load(model, _ => throw unsupported)));
        Assert.AreSame(canceled, Assert.ThrowsExactly<OperationCanceledException>(() => LLamaProjector.Load(model, _ => throw canceled)));
    }

    private static ModelInfo ProjectorModel(ModelOperations operation, LLamaModelOptions options) => new(operation.ToString())
    {
        Properties = new Dictionary<string, object> { ["llama.options"] = options },
        Capabilities = new ModelCapabilities
        {
            Chat = operation == ModelOperations.Chat,
            Embeddings = operation == ModelOperations.Embeddings,
            Reranking = operation == ModelOperations.Reranking
        },
        Reasoning = ReasoningCapabilities.None
    };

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
