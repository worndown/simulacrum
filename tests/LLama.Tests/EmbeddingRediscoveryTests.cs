using System.Text.Json;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingRediscoveryTests
{
    [TestMethod]
    [DataRow("bert", 1, false)]
    [DataRow("nomic-bert", 2, false)]
    [DataRow("jina-bert-v2", 3, false)]
    [DataRow("qwen3", 3, false)]
    [DataRow("mistral3", 1, false)]
    [DataRow("llama", 3, true)]
    public async Task Refresh_PreservesMetadataAndProjectorsAcrossAllCatalogs(string architecture, int pooling, bool explicitOperation)
    {
        using GgufTestFiles files = new();
        using GgufTestFiles projectors = new();
        string chat = files.Model();
        string projector = projectors.Projector();
        string embeddingProjector = files.Projector("one/mmproj.gguf");
        string embedding = files.Embedding("one/same.gguf", architecture: architecture,
            outputDimensions: 384, pooling: pooling);
        files.Embedding("two/same.gguf", dimensions: 256);
        files.Embedding("incomplete.gguf", pooling: null);
        files.Embedding("rank.gguf", pooling: 4);
        string excluded = files.Model("excluded.gguf");
        WriteSidecar(excluded, "None", null);
        // Embedding discovery must also preserve settings that never enter chat validation.
        string sidecar = embedding + ".simulacrum.json";
        File.WriteAllText(sidecar,
            $$"""{"schemaVersion":1,"toolProfile":"unimplemented","projectorPath":"mmproj.gguf","enableVision":true{{(explicitOperation ? ",\"operations\":\"Embeddings\"" : "")}}}""");
        LLamaProviderOptions options = new()
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = new Dictionary<string, LLamaModelOptions>
            {
                [chat] = new() { ProjectorPath = projector, ToolProfile = "generic-json" }
            }
        };
        using LLamaModelProvider provider = new(options);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        ModelInfo discovered = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(model => (string)model.Properties!["path"] == embedding);
        Assert.AreEqual(384, discovered.Embedding!.DefaultDimensions!.Value);
        Assert.IsTrue(discovered.Embedding?.SupportsDimensionReduction);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo refreshed = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(model => (string)model.Properties!["path"] == embedding);
        Assert.IsTrue(refreshed.Embedding?.SupportsDimensionReduction);
        Assert.AreEqual("768", refreshed.Properties![$"{architecture}.embedding_length"]);
        Assert.AreEqual("384", refreshed.Properties[$"{architecture}.embedding_length_out"]);
        Assert.AreEqual(pooling.ToString(), refreshed.Properties[$"{architecture}.pooling_type"]);
        Assert.AreEqual("False", refreshed.Properties[$"{architecture}.attention.causal"]);
        Assert.AreEqual(ModelOperations.Embeddings, Options(refreshed).Operations);
        Assert.AreEqual(384, Options(refreshed).EmbeddingDimensions);
        Assert.AreEqual("unimplemented", Options(refreshed).ToolProfile);
        Assert.AreEqual(embeddingProjector, Options(refreshed).ProjectorPath);
        LLamaCapabilityReport report = (LLamaCapabilityReport)refreshed.Properties["llama.capabilities"];
        Assert.AreEqual(LLamaSupportState.Supported, report.Image.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
    }

    [TestMethod]
    [DataRow("architecture")]
    [DataRow("output-width")]
    [DataRow("hidden-width")]
    [DataRow("context-length")]
    [DataRow("pooling")]
    [DataRow("causal-attention")]
    [DataRow("invalid-output-width")]
    public async Task ChangedEmbeddingMetadata_UpdatesCatalog(string change)
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Embedding();
        using LLamaModelProvider provider = files.Discover();
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        ModelInfo previous = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        switch (change)
        {
            case "architecture": files.Embedding(architecture: "llama"); break;
            case "output-width": files.Embedding(outputDimensions: 384); break;
            case "hidden-width": files.Embedding(dimensions: 256); break;
            case "context-length": files.Embedding(contextLength: 1024); break;
            case "pooling": files.Embedding(pooling: 4); break;
            case "causal-attention": files.Embedding(causal: true); break;
            case "invalid-output-width": files.Embedding(outputDimensions: 0); break;
        }

        // Even equal-length changes with the same timestamp must be discovered.
        File.SetLastWriteTimeUtc(path, lastWrite);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        if (change is "pooling" or "invalid-output-width")
        {
            Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
            Assert.HasCount(change == "pooling" ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        }
        else
        {
            ModelInfo embedding = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
            Assert.AreEqual(change == "output-width" ? 384 : change == "hidden-width" ? 256 : 768, embedding.Embedding!.DefaultDimensions!.Value);
            Assert.AreEqual(change == "context-length" ? 1024 : 512, embedding.ContextLength!.Value);
            string architecture = change == "architecture" ? "llama" : "bert";
            Assert.AreEqual(architecture, embedding.Properties!["arch"]);
            Assert.AreEqual(change == "causal-attention" ? "True" : "False", embedding.Properties[$"{architecture}.attention.causal"]);
        }

        Assert.AreEqual(768, previous.Embedding!.DefaultDimensions!.Value);
    }

    [TestMethod]
    public async Task ChangedExcludedEncoderMetadata_CanEnterTheEmbeddingCatalog()
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Embedding(pooling: null);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        files.Embedding(pooling: 2);
        File.SetLastWriteTimeUtc(path, lastWrite);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreEqual(768, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
    }

    [TestMethod]
    [DataRow("Chat", null, "Embeddings", 256)]
    [DataRow("Embeddings", 128, "Chat", null)]
    [DataRow("Embeddings", 128, "Embeddings", 256)]
    [DataRow("Chat", null, "None", null)]
    [DataRow("Embeddings", 128, "None", null)]
    [DataRow("None", null, "Embeddings", 256)]
    [DataRow("Embeddings", 128, null, null)]
    [DataRow(null, null, "Embeddings", 256)]
    public async Task ChangedOrRemovedSidecars_ReclassifyModels(string? initialOperation, int? initialDimensions,
        string? operation, int? dimensions)
    {
        using GgufTestFiles files = new();
        // Removing a sidecar restores automatic decoder embedding classification and hidden width.
        string path = files.Embedding(architecture: "llama", pooling: 3);
        if (initialOperation is not null) WriteSidecar(path, initialOperation, initialDimensions);
        using LLamaModelProvider provider = files.Discover();
        if (operation is null)
        {
            File.Delete(path + ".simulacrum.json");
        }
        else
        {
            WriteSidecar(path, operation, dimensions);
        }

        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(operation == "Chat" ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(operation is null or "Embeddings" ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        if (operation is null or "Embeddings")
        {
            Assert.AreEqual(dimensions ?? 768, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AddedOrRemovedEmbeddingFiles_UpdateCatalog(bool add)
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Embedding("one/same.gguf");
        using LLamaModelProvider provider = files.Discover();
        if (add) files.Embedding("two/same.gguf", dimensions: 256);
        else File.Delete(path);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(add ? 2 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        if (add)
        {
            Assert.IsTrue((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).All(model => model.Id == "same"));
            Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Select(model => model.Properties!["path"]).Distinct());
            Assert.AreEqual(256, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(model => (string)model.Properties!["path"] != path).Embedding!.DefaultDimensions!.Value);
        }
    }

    [TestMethod]
    public async Task CaseOnlyEmbeddingRename_UpdatesIdAndPath()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("embedding-bf16.gguf");
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        long length = new FileInfo(path).Length;
        using LLamaModelProvider provider = files.Discover();
        string renamedPath = Path.Combine(files.DirectoryPath, "embedding-BF16.gguf");
        string intermediatePath = Path.Combine(files.DirectoryPath, "renaming.gguf");
        File.Move(path, intermediatePath);
        File.Move(intermediatePath, renamedPath);
        File.SetLastWriteTimeUtc(renamedPath, lastWrite);
        Assert.AreEqual(length, new FileInfo(renamedPath).Length);
        Assert.AreEqual(lastWrite, File.GetLastWriteTimeUtc(renamedPath));
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual("embedding-BF16", model.Id);
        Assert.AreEqual(renamedPath, model.Properties!["path"]);
    }

    private static void WriteSidecar(string modelPath, string operation, int? dimensions) =>
        File.WriteAllText(modelPath + ".simulacrum.json", JsonSerializer.Serialize(new
        {
            schemaVersion = 1, operations = operation, embeddingDimensions = dimensions
        }));

    private static LLamaModelOptions Options(ModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];
}
