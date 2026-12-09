using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.RerankingDiscoveryTests;
using static Simulacrum.AI.LLama.Tests.RerankingModelCacheTests;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingProviderTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Factories_ValidateDescriptorsBeforeLoadingWeights(bool explicitOptions)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        using LLamaProvider concrete = new(new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) => throw new AssertFailedException("Reranking factories must not create a chat client."), files.CacheDirectory);
        IAIProvider provider = concrete;
        Assert.IsEmpty(provider.SupportedRerankingModels);
        IReranker CreateClient(IRerankingModelInfo model) => explicitOptions
            ? provider.GetReranker(model, new LLamaRerankingOptions())
            : provider.GetReranker(model);

        Assert.ThrowsExactly<ArgumentNullException>(() => CreateClient(null!));
        foreach (ModelOperations operation in new[] { ModelOperations.None, ModelOperations.Chat, ModelOperations.Embeddings })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => CreateClient(new CustomDescriptor(operation, 4096, path)));
            StringAssert.Contains(error.Message, "reranking operation");
        }
        foreach (int context in new[] { 0, -1 })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => CreateClient(new CustomDescriptor(ModelOperations.Reranking, context, path)));
            StringAssert.Contains(error.Message, "context length must be positive");
        }
        foreach (object? invalidPath in new object?[] { null, "", " \t", 123 })
        {
            ArgumentException error = Assert.ThrowsExactly<ArgumentException>(() => CreateClient(new CustomDescriptor(ModelOperations.Reranking, 4096, invalidPath)));
            StringAssert.Contains(error.Message, "path metadata");
        }
        string missing = Path.Combine(files.DirectoryPath, "missing.gguf");
        FileNotFoundException missingFile = Assert.ThrowsExactly<FileNotFoundException>(() => CreateClient(new CustomDescriptor(ModelOperations.Reranking, 4096, missing)));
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
        using LLamaProvider concrete = Create(files);
        IAIProvider provider = concrete;
        IRerankingModelInfo model = new RerankingModelInfo("External publisher", "external", "External model", 4096);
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
        using LLamaProvider concrete = Create(files);
        IAIProvider provider = concrete;
        string path = RerankerTestSupport.HeadFile(files, 1024, scenario == "head" ? 3UL : 2UL);
        IRerankingModelInfo model = RerankerTestSupport.Model(properties: new()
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
    public void NemotronDiscovery_DoesNotEnableAnUnimplementedNativeProfile(bool explicitOptions)
    {
        using GgufTestFiles files = new();
        // Synthetic discovery intent only, not an inspected Nemotron export contract.
        files.Model("Nemotron-Reranker-future.gguf", name: "Nemotron Reranker future",
            architecture: "nemotron", additionalMetadata: [GgufTestFiles.Int("nemotron.pooling_type", 4)]);
        using LLamaProvider concrete = Create(files);
        IAIProvider provider = concrete;
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        IRerankingModelInfo model = provider.SupportedRerankingModels.Single();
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
        using LLamaProvider provider = Create(files);
        IReadOnlyList<IModelInfo> chat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        IReadOnlyList<IRerankingModelInfo> reranking = provider.SupportedRerankingModels;
        files.Model("chat-two.gguf");
        files.Embedding("embedding-two.gguf");
        WriteQwen(files, "rank-two.gguf");
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.HasCount(2, provider.SupportedModels);
        Assert.HasCount(2, provider.SupportedEmbeddingModels);
        Assert.HasCount(2, provider.SupportedRerankingModels);
        Assert.HasCount(1, chat);
        Assert.HasCount(1, embeddings);
        Assert.HasCount(1, reranking);
    }

    [TestMethod]
    [DataRow("configuration")]
    [DataRow("cache-storage")]
    [DataRow("cancellation")]
    public async Task FailedRefresh_PreservesAllCatalogsAndCache(string failure)
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        string rank = WriteQwen(files, "rank.gguf");
        using LLamaProvider provider = Create(files);
        IReadOnlyList<IModelInfo> chat = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        IReadOnlyList<IRerankingModelInfo> reranking = provider.SupportedRerankingModels;
        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        string cache = File.ReadAllText(cachePath);
        WriteQwen(files, "rank-two.gguf");
        switch (failure)
        {
            case "configuration":
                File.WriteAllText(rank + ".simulacrum.json", """{"schemaVersion":1,"operations":"Chat"}""");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => provider.RefreshModelsAsync(CancellationToken.None));
                break;
            case "cache-storage":
                using (FileStream locked = new(cachePath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Exception error = await Assert.ThrowsAsync<Exception>(() => provider.RefreshModelsAsync(CancellationToken.None));
                    Assert.IsTrue(error is IOException or UnauthorizedAccessException);
                }
                break;
            case "cancellation":
                using (CancellationTokenSource cancellation = new())
                {
                    cancellation.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(() => provider.RefreshModelsAsync(cancellation.Token));
                }
                break;
        }

        Assert.AreSame(chat, provider.SupportedModels);
        Assert.AreSame(embeddings, provider.SupportedEmbeddingModels);
        Assert.AreSame(reranking, provider.SupportedRerankingModels);
        Assert.AreEqual(cache, File.ReadAllText(cachePath));
        Assert.IsEmpty(Directory.GetFiles(files.CacheDirectory, "*.tmp"));
    }

    private sealed class CustomDescriptor(ModelOperations operations, int context, object? path) : IRerankingModelInfo
    {
        public string Publisher => "External publisher";
        public string Id => "Qwen3-Reranker-external";
        public string Name => "Qwen3 Reranker external";
        public ModelOperations Operations => operations;
        public int ContextLength => context;
        public int MaxTokens => 0;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Scalar;
        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;
        public IReadOnlyDictionary<string, object>? Properties { get; } = path is null
            ? null : new Dictionary<string, object> { ["path"] = path, ["arch"] = "qwen3" };
        public bool Equals(IModelInfo? other) => ReferenceEquals(this, other);
    }
}
