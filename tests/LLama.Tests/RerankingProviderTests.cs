using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.RerankingDiscoveryTests;
using static Simulacrum.AI.LLama.Tests.RerankingRediscoveryTests;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingProviderTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Factories_ValidateDescriptorsBeforeLoadingWeights(bool explicitOptions)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        using LLamaModelProvider concrete = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) => throw new AssertFailedException("Reranking factories must not create a chat client."));
        IModelProvider provider = concrete;
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        IReranker CreateClient(ModelInfo model) => explicitOptions
            ? provider.GetReranker(model, new LLamaRerankingOptions())
            : provider.GetReranker(model);

        Assert.ThrowsExactly<ArgumentNullException>(() => CreateClient(null!));
        foreach (ModelOperations operation in new[] { ModelOperations.None, ModelOperations.Chat, ModelOperations.Embeddings })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => CreateClient(Descriptor(operation, 4096, path)));
            StringAssert.Contains(error.Message, "reranking operation");
        }
        foreach (int? context in new int?[] { null })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => CreateClient(Descriptor(ModelOperations.Reranking, context, path)));
            StringAssert.Contains(error.Message, "context length must be positive");
        }
        foreach (object? invalidPath in new object?[] { null, "", " \t", 123 })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => CreateClient(Descriptor(ModelOperations.Reranking, 4096, invalidPath)));
            StringAssert.Contains(error.Message, "path metadata");
        }
        string missing = Path.Combine(files.DirectoryPath, "missing.gguf");
        FileNotFoundException missingFile = Assert.ThrowsExactly<FileNotFoundException>(() => CreateClient(Descriptor(ModelOperations.Reranking, 4096, missing)));
        Assert.AreEqual(missing, missingFile.FileName);
        Assert.ThrowsExactly<ArgumentNullException>(() => provider.GetReranker(null!, null!));
    }

    [TestMethod]
    [DataRow("context-zero", "ContextSize")]
    [DataRow("context-too-large", "ContextSize")]
    [DataRow("gpu", "GpuLayerCount")]
    [DataRow("batch", "BatchSize")]
    [DataRow("micro-batch", "MicroBatchSize")]
    [DataRow("independent-default", "MicroBatchSize")]
    [DataRow("micro-batch-too-large", "MicroBatchSize")]
    public void Factory_ValidatesExecutionOptionsBeforeProfileOrNativeLoading(string scenario, string parameter)
    {
        using GgufTestFiles files = new();
        files.Model();
        using LLamaModelProvider concrete = files.Discover();
        IModelProvider provider = concrete;
        ModelInfo model = new ModelInfo("external")
        {
            Publisher = "External publisher",
            Name = "External model",
            ContextLength = 4096,
            Capabilities = new ModelCapabilities { Reranking = true, Functions = false },
            InputModality = Modalities.Text,
            OutputModality = Modalities.Scalar,
            Reasoning = ReasoningCapabilities.None
        };
        LLamaRerankingOptions options = scenario switch
        {
            "context-zero" => new() { ContextSize = 0 },
            "context-too-large" => new() { ContextSize = 4097 },
            "gpu" => new() { GpuLayerCount = -2 },
            "batch" => new() { BatchSize = 0 },
            "micro-batch" => new() { MicroBatchSize = 0 },
            "independent-default" => new() { BatchSize = 32 },
            _ => new() { MicroBatchSize = 513 }
        };

        ArgumentOutOfRangeException error = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => provider.GetReranker(model, options));
        Assert.AreEqual(parameter, error.ParamName);
    }

    [TestMethod]
    [DataRow("profile")]
    [DataRow("labels")]
    [DataRow("template")]
    [DataRow("head")]
    public void Factories_ValidateProfileAndHeadWithoutReadingTensorDataOrLoadingWeights(string scenario)
    {
        using GgufTestFiles files = new();
        files.Model();
        using LLamaModelProvider concrete = files.Discover();
        IModelProvider provider = concrete;
        string path = RerankerTestSupport.HeadFile(files, 1024, scenario == "head" ? 3UL : 2UL);
        ModelInfo model = RerankerTestSupport.Model(properties: new()
        {
            ["path"] = path,
            ["arch"] = scenario == "profile" ? "nemotron" : "qwen3",
            ["qwen3.classifier.output_labels"] = scenario == "labels" ? new[] { "positive", "negative" } : new[] { "yes", "no" },
            ["tokenizer.chat_template.rerank"] = scenario == "template" ? "{{ messages }}" : LLamaRerankTemplate.Reference
        });
        string expected = scenario switch
        {
            "profile" => "profile matches",
            "labels" => "classifier output labels",
            "template" => "template",
            _ => "cls.output.weight"
        };

        foreach (Func<IReranker> factory in new Func<IReranker>[]
        {
            () => provider.GetReranker(model),
            () => provider.GetReranker(model, new LLamaRerankingOptions()),
            () => provider.GetReranker(model, null!)
        })
        {
            NotSupportedException error = Assert.ThrowsExactly<NotSupportedException>(() => factory());
            StringAssert.Contains(error.Message, expected);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NemotronDiscovery_DoesNotEnableAnUnimplementedNativeProfile(bool explicitOptions)
    {
        using GgufTestFiles files = new();
        // Synthetic discovery intent only, not an inspected Nemotron export contract.
        files.Model("Nemotron-Reranker-future.gguf", name: "Nemotron Reranker future",
            architecture: "nemotron", additionalMetadata: [GgufTestFiles.Int("nemotron.pooling_type", 4)]);
        using LLamaModelProvider concrete = files.Discover();
        IModelProvider provider = concrete;
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Single();
        Assert.AreEqual("rank-pooling", model.Properties!["llama.reranking_detection"]);

        NotSupportedException error = Assert.ThrowsExactly<NotSupportedException>(() => explicitOptions
            ? provider.GetReranker(model, new LLamaRerankingOptions { GpuLayerCount = 0 })
            : provider.GetReranker(model));
        StringAssert.Contains(error.Message, "No implemented reranking profile");
        // TODO: Add Nemotron token/score/context/lifetime acceptance after the next
        // LLamaSharp release supports it; do not reuse Qwen-specific assumptions.
    }

    [TestMethod]
    public async Task Refresh_ReplacesThreeCatalogsTogetherAndLeavesPreviousCollectionsUnchanged()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        WriteQwen(files, "rank.gguf");
        using LLamaModelProvider provider = files.Discover();
        IReadOnlyList<ModelInfo> chatSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> chat = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> embeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> embeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();
        IReadOnlyList<ModelInfo> rerankingSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> reranking = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray();
        files.Model("chat-two.gguf");
        files.Embedding("embedding-two.gguf");
        WriteQwen(files, "rank-two.gguf");
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        Assert.HasCount(1, chat);
        Assert.HasCount(1, embeddings);
        Assert.HasCount(1, reranking);
    }

    [TestMethod]
    [DataRow("configuration")]
    [DataRow("cancellation")]
    public async Task FailedRefresh_PreservesAllCatalogs(string failure)
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        string rank = WriteQwen(files, "rank.gguf");
        using LLamaModelProvider provider = files.Discover();
        IReadOnlyList<ModelInfo> chatSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> chat = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> embeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> embeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();
        IReadOnlyList<ModelInfo> rerankingSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> reranking = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray();
        WriteQwen(files, "rank-two.gguf");
        switch (failure)
        {
            case "configuration":
                File.WriteAllText(rank + ".simulacrum.json", """{"schemaVersion":1,"operations":"Chat"}""");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
                break;
            case "cancellation":
                using (CancellationTokenSource cancellation = new())
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(() => provider.GetModelsAsync(refresh: true, cancellationToken: cancellation.Token));
                }
                break;
        }

        Assert.AreSame(chatSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(embeddingsSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(rerankingSnapshot, (await provider.GetModelsAsync()));
    }

    private static ModelInfo Descriptor(ModelOperations operations, int? context, object? path) => new("external")
    {
        ContextLength = context,
        Capabilities = new() { Chat = operations.HasFlag(ModelOperations.Chat), Embeddings = operations.HasFlag(ModelOperations.Embeddings), Reranking = operations.HasFlag(ModelOperations.Reranking) },
        Properties = path is null ? null : new Dictionary<string, object> { ["path"] = path, ["arch"] = "qwen3" },
    };
}
