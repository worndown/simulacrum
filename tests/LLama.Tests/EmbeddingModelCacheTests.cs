using System.Text.Json;
using System.Text.Json.Nodes;
using Simulacrum.AI.Providers.LLama;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingModelCacheTests
{
    [TestMethod]
    [DataRow("bert", 1, false)]
    [DataRow("nomic-bert", 2, false)]
    [DataRow("jina-bert-v2", 3, false)]
    [DataRow("qwen3", 3, false)]
    [DataRow("mistral3", 1, false)]
    [DataRow("llama", 3, true)]
    public void Version6WarmLoading_RestoresAllCatalogsWithoutReadingInputs(string architecture, int pooling, bool explicitOperation)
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
        // Embedding restoration must also preserve settings that never enter chat validation.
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
        using LLamaProvider cold = Create(files, options);
        Assert.HasCount(1, cold.SupportedModels);
        Assert.HasCount(2, cold.SupportedEmbeddingModels);
        Assert.HasCount(1, cold.SupportedRerankingModels);
        IEmbeddingModelInfo discovered = cold.SupportedEmbeddingModels.Single(model => (string)model.Properties!["path"] == embedding);
        Assert.AreEqual(384, discovered.DefaultDimensions);
        Assert.IsTrue(discovered.SupportsDimensionReduction);
        string cachePath = CachePath(files);
        string previous = File.ReadAllText(cachePath);
        DateTime lastWrite = File.GetLastWriteTimeUtc(cachePath);
        JsonNode envelope = JsonNode.Parse(previous)!;
        Assert.AreEqual(1, envelope["version"]!.GetValue<int>());
        Assert.AreEqual(7, envelope["payload"]!["version"]!.GetValue<int>());

        // Deny content access to every GGUF, sidecar, and the external projector.
        List<FileStream> locks = Directory.GetFiles(files.DirectoryPath, "*.gguf", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(files.DirectoryPath, "*.simulacrum.json", SearchOption.AllDirectories))
            .Append(projector).Select(Lock).ToList();
        try
        {
            using LLamaProvider warm = Create(files, options);
            AssertEquivalentCatalogs(cold, warm);
            IEmbeddingModelInfo restored = warm.SupportedEmbeddingModels.Single(model => (string)model.Properties!["path"] == embedding);
            Assert.IsTrue(restored.SupportsDimensionReduction);
            Assert.AreEqual("768", restored.Properties![$"{architecture}.embedding_length"]);
            Assert.AreEqual("384", restored.Properties[$"{architecture}.embedding_length_out"]);
            Assert.AreEqual(pooling.ToString(), restored.Properties[$"{architecture}.pooling_type"]);
            Assert.AreEqual("False", restored.Properties[$"{architecture}.attention.causal"]);
            Assert.AreEqual(ModelOperations.Embeddings, Options(restored).Operations);
            Assert.AreEqual(384, Options(restored).EmbeddingDimensions);
            Assert.AreEqual("unimplemented", Options(restored).ToolProfile);
            Assert.AreEqual(embeddingProjector, Options(restored).ProjectorPath);
            LLamaCapabilityReport report = (LLamaCapabilityReport)restored.Properties["llama.capabilities"];
            Assert.AreEqual(LLamaSupportState.Supported, report.Image.ModelSupport);
            Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
            Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IEmbeddingModelInfo>)warm.SupportedEmbeddingModels).Clear());
            Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)restored.Properties).Clear());
            Assert.AreEqual(previous, File.ReadAllText(cachePath));
            Assert.AreEqual(lastWrite, File.GetLastWriteTimeUtc(cachePath));
        }
        finally
        {
            foreach (FileStream stream in locks) stream.Dispose();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Version2Snapshots_ForceRediscoveryEvenWithUnchangedFiles(bool missingEmbeddingMetadata)
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding(outputDimensions: 384);
        using LLamaProvider cold = Create(files);
        string cachePath = CachePath(files);
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        envelope["payload"]!["version"] = 2;
        foreach (JsonNode? entry in envelope["payload"]!["models"]!.AsArray())
        {
            JsonObject metadata = entry!["model"]!["metadata"]!.AsObject();
            metadata["general.name"] = "Stale cached name";
            if (missingEmbeddingMetadata)
            {
                foreach (string key in metadata.Select(pair => pair.Key).Where(key => key.StartsWith("bert.", StringComparison.Ordinal) && key != "bert.context_length").ToArray())
                {
                    metadata.Remove(key);
                }

                JsonObject options = entry["configuration"]!["options"]!.AsObject();
                options.Remove("operations");
                options.Remove("embeddingDimensions");
            }
        }

        File.WriteAllText(cachePath, envelope.ToJsonString());
        using LLamaProvider restored = Create(files);
        AssertEquivalentCatalogs(cold, restored);
        Assert.AreEqual(384, restored.SupportedEmbeddingModels.Single().DefaultDimensions);
        Assert.AreEqual(7, JsonNode.Parse(File.ReadAllText(cachePath))!["payload"]!["version"]!.GetValue<int>());
        AssertWarmCatalog(files, restored);
    }

    [TestMethod]
    public void Version3Snapshot_WithDecoderResolvedAsChatForcesRediscoveryDespiteUnchangedFiles()
    {
        using GgufTestFiles files = new();
        files.Model();
        string decoder = files.Embedding("decoder.gguf", architecture: "qwen3", dimensions: 1024, pooling: 3);
        using LLamaProvider cold = Create(files);
        Assert.HasCount(1, cold.SupportedModels);
        Assert.HasCount(1, cold.SupportedEmbeddingModels);
        string cachePath = CachePath(files);
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        envelope["payload"]!["version"] = 3;
        JsonNode staleDecoder = envelope["payload"]!["models"]!.AsArray()
            .Single(entry => entry!["model"]!["path"]!.GetValue<string>() == decoder)!;
        JsonObject options = staleDecoder["configuration"]!["options"]!.AsObject();
        options["operations"] = (int)ModelOperations.Chat;
        options.Remove("embeddingDimensions");
        // Resolved operations restore as explicit choices; only the version bump invalidates this stale chat.
        JsonSerializerOptions serialization = new(JsonSerializerDefaults.Web);
        LLamaModelOptions staleOptions = options.Deserialize<LLamaModelOptions>(serialization)!;
        GgufModelFile staleModel = staleDecoder["model"]!.Deserialize<GgufModelFile>(serialization)!;
        Assert.AreEqual(ModelOperations.Chat, staleOptions.Operations);
        Assert.AreEqual(staleOptions, LLamaModel.Classify(staleModel, staleOptions));
        File.WriteAllText(cachePath, envelope.ToJsonString());
        using LLamaProvider restored = Create(files);
        AssertEquivalentCatalogs(cold, restored);
        Assert.AreEqual(decoder, restored.SupportedEmbeddingModels.Single().Properties!["path"]);
        Assert.AreEqual(1024, restored.SupportedEmbeddingModels.Single().DefaultDimensions);
        Assert.AreEqual(1, JsonNode.Parse(File.ReadAllText(cachePath))!["version"]!.GetValue<int>());
        Assert.AreEqual(7, JsonNode.Parse(File.ReadAllText(cachePath))!["payload"]!["version"]!.GetValue<int>());
        AssertWarmCatalog(files, restored);
    }

    [TestMethod]
    public void Version5Snapshots_ResolveEmbeddingProjectorOnRediscovery()
    {
        using GgufTestFiles files = new();
        files.Embedding();
        string projector = files.Projector();
        using LLamaProvider cold = Create(files);
        string cachePath = CachePath(files);
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        JsonNode payload = envelope["payload"]!;
        payload["version"] = 5;
        JsonObject configuration = payload["models"]!.AsArray().Single()!["configuration"]!.AsObject();
        configuration.Remove("projector");
        configuration.Remove("projectorSource");
        configuration["options"]!.AsObject().Remove("projectorPath");
        File.WriteAllText(cachePath, envelope.ToJsonString());

        using LLamaProvider restored = Create(files);
        Assert.AreEqual(projector, Options(restored.SupportedEmbeddingModels.Single()).ProjectorPath);
        AssertWarmCatalog(files, restored);
    }

    [TestMethod]
    [DataRow("architecture")]
    [DataRow("output-width")]
    [DataRow("hidden-width")]
    [DataRow("context-length")]
    [DataRow("pooling")]
    [DataRow("causal-attention")]
    [DataRow("invalid-output-width")]
    public void ChangedEmbeddingMetadata_InvalidatesSnapshot(string change)
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Embedding();
        using LLamaProvider first = Create(files);
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        string previous = File.ReadAllText(CachePath(files));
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

        // Detect even an equal-length metadata change independently of filesystem clock precision.
        File.SetLastWriteTimeUtc(path, lastWrite.AddSeconds(2));
        using LLamaProvider second = Create(files);
        Assert.AreNotEqual(previous, File.ReadAllText(CachePath(files)));
        Assert.HasCount(1, second.SupportedModels);
        if (change is "pooling" or "invalid-output-width")
        {
            Assert.IsEmpty(second.SupportedEmbeddingModels);
            Assert.HasCount(change == "pooling" ? 1 : 0, second.SupportedRerankingModels);
        }
        else
        {
            IEmbeddingModelInfo embedding = second.SupportedEmbeddingModels.Single();
            Assert.AreEqual(change == "output-width" ? 384 : change == "hidden-width" ? 256 : 768, embedding.DefaultDimensions);
            Assert.AreEqual(change == "context-length" ? 1024 : 512, embedding.ContextLength);
            string architecture = change == "architecture" ? "llama" : "bert";
            Assert.AreEqual(architecture, embedding.Properties!["arch"]);
            Assert.AreEqual(change == "causal-attention" ? "True" : "False", embedding.Properties[$"{architecture}.attention.causal"]);
        }

        Assert.AreEqual(768, first.SupportedEmbeddingModels.Single().DefaultDimensions);
        AssertWarmCatalog(files, second);
    }

    [TestMethod]
    public void ChangedExcludedEncoderMetadata_CanEnterTheEmbeddingCatalog()
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Embedding(pooling: null);
        using LLamaProvider first = Create(files);
        Assert.IsEmpty(first.SupportedEmbeddingModels);
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        files.Embedding(pooling: 2);
        File.SetLastWriteTimeUtc(path, lastWrite.AddSeconds(2));
        using LLamaProvider second = Create(files);
        Assert.HasCount(1, second.SupportedModels);
        Assert.AreEqual(768, second.SupportedEmbeddingModels.Single().DefaultDimensions);
        AssertWarmCatalog(files, second);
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
    public void ChangedOrRemovedSidecars_ReclassifyWarmCatalogs(string? initialOperation, int? initialDimensions,
        string? operation, int? dimensions)
    {
        using GgufTestFiles files = new();
        // Removing a sidecar restores automatic decoder embedding classification and hidden width.
        string path = files.Embedding(architecture: "llama", pooling: 3);
        if (initialOperation is not null) WriteSidecar(path, initialOperation, initialDimensions);
        using LLamaProvider first = Create(files);
        string previous = File.ReadAllText(CachePath(files));
        if (operation is null)
        {
            File.Delete(path + ".simulacrum.json");
        }
        else
        {
            DateTime lastWrite = File.GetLastWriteTimeUtc(path + ".simulacrum.json");
            WriteSidecar(path, operation, dimensions);
            File.SetLastWriteTimeUtc(path + ".simulacrum.json", lastWrite.AddSeconds(2));
        }

        using LLamaProvider second = Create(files);
        Assert.AreNotEqual(previous, File.ReadAllText(CachePath(files)));
        Assert.HasCount(operation == "Chat" ? 1 : 0, second.SupportedModels);
        Assert.HasCount(operation is null or "Embeddings" ? 1 : 0, second.SupportedEmbeddingModels);
        if (operation is null or "Embeddings")
        {
            Assert.AreEqual(dimensions ?? 768, second.SupportedEmbeddingModels.Single().DefaultDimensions);
        }

        AssertWarmCatalog(files, second);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AddedOrRemovedEmbeddingFiles_InvalidateSnapshot(bool add)
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Embedding("one/same.gguf");
        using LLamaProvider first = Create(files);
        if (add) files.Embedding("two/same.gguf", dimensions: 256);
        else File.Delete(path);
        using LLamaProvider second = Create(files);
        Assert.HasCount(1, second.SupportedModels);
        Assert.HasCount(add ? 2 : 0, second.SupportedEmbeddingModels);
        if (add)
        {
            Assert.IsTrue(second.SupportedEmbeddingModels.All(model => model.Id == "same"));
            Assert.HasCount(2, second.SupportedEmbeddingModels.Select(model => model.Properties!["path"]).Distinct());
            Assert.AreEqual(256, second.SupportedEmbeddingModels.Single(model => (string)model.Properties!["path"] != path).DefaultDimensions);
        }

        AssertWarmCatalog(files, second);
    }

    [TestMethod]
    public void CaseOnlyEmbeddingRename_UpdatesWarmIdAndPath()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("embedding-bf16.gguf");
        DateTime lastWrite = File.GetLastWriteTimeUtc(path);
        long length = new FileInfo(path).Length;
        using LLamaProvider first = Create(files);
        string renamedPath = Path.Combine(files.DirectoryPath, "embedding-BF16.gguf");
        string intermediatePath = Path.Combine(files.DirectoryPath, "renaming.gguf");
        File.Move(path, intermediatePath);
        File.Move(intermediatePath, renamedPath);
        File.SetLastWriteTimeUtc(renamedPath, lastWrite);
        Assert.AreEqual(length, new FileInfo(renamedPath).Length);
        Assert.AreEqual(lastWrite, File.GetLastWriteTimeUtc(renamedPath));
        using LLamaProvider second = Create(files);
        IEmbeddingModelInfo model = second.SupportedEmbeddingModels.Single();
        Assert.AreEqual("embedding-BF16", model.Id);
        Assert.AreEqual(renamedPath, model.Properties!["path"]);
        AssertWarmCatalog(files, second);
    }

    [TestMethod]
    public void OperationAndDimensionOverrides_HaveIndependentWarmCacheScopes()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding();
        LLamaModelOptions[] overrides =
        [
            new() { Operations = ModelOperations.Embeddings, EmbeddingDimensions = 128 },
            new() { Operations = ModelOperations.Chat, EmbeddingDimensions = 128 },
            new() { Operations = ModelOperations.Embeddings, EmbeddingDimensions = 256 },
            new() { Operations = ModelOperations.None, EmbeddingDimensions = 128 }
        ];
        foreach (LLamaModelOptions modelOptions in overrides)
        {
            using LLamaProvider cold = Create(files, Override(files, "embedding.gguf", modelOptions));
            AssertOverrideCatalog(cold, modelOptions);
        }

        Assert.HasCount(overrides.Length, Directory.GetFiles(files.CacheDirectory, "*.models.json"));
        using FileStream locked = Lock(path);
        foreach (LLamaModelOptions modelOptions in overrides)
        {
            // Equivalent canonical paths must reuse the same scope with the new fields intact.
            using LLamaProvider warm = Create(files, Override(files, path, modelOptions));
            AssertOverrideCatalog(warm, modelOptions);
        }

        Assert.HasCount(overrides.Length, Directory.GetFiles(files.CacheDirectory, "*.models.json"));
    }

    [TestMethod]
    [DataRow(ModelOperations.Chat | ModelOperations.Embeddings, 128)]
    [DataRow(ModelOperations.Embeddings, 0)]
    public void InvalidNewOverrides_CannotReuseValidSnapshot(ModelOperations operation, int dimensions)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding();
        using LLamaProvider first = Create(files, Override(files, path,
            new LLamaModelOptions { Operations = ModelOperations.Embeddings, EmbeddingDimensions = 128 }));
        string previous = File.ReadAllText(CachePath(files));
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            Override(files, path, new LLamaModelOptions { Operations = operation, EmbeddingDimensions = dimensions })));
        Assert.Contains(path, error.Message);
        Assert.HasCount(1, Directory.GetFiles(files.CacheDirectory, "*.models.json"));
        Assert.AreEqual(previous, File.ReadAllText(CachePath(files)));
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public void FailedRediscovery_PreservesPreviousSnapshot(int version)
    {
        using GgufTestFiles files = new();
        files.Model();
        string embedding = files.Embedding();
        using LLamaProvider first = Create(files);
        string cachePath = CachePath(files);
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        envelope["payload"]!["version"] = version;
        File.WriteAllText(cachePath, envelope.ToJsonString());
        string previous = File.ReadAllText(cachePath);
        WriteSidecar(embedding, "Embeddings", 0);
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files));
        Assert.Contains(embedding, error.Message);
        Assert.AreEqual(previous, File.ReadAllText(cachePath));
        Assert.HasCount(1, first.SupportedModels);
        Assert.AreEqual(768, first.SupportedEmbeddingModels.Single().DefaultDimensions);
    }

    private static void AssertWarmCatalog(GgufTestFiles files, LLamaProvider expected)
    {
        List<FileStream> locks = Directory.GetFiles(files.DirectoryPath, "*.gguf", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(files.DirectoryPath, "*.simulacrum.json", SearchOption.AllDirectories))
            .Select(Lock).ToList();
        try
        {
            using LLamaProvider restored = Create(files);
            AssertEquivalentCatalogs(expected, restored);
        }
        finally
        {
            foreach (FileStream stream in locks) stream.Dispose();
        }
    }

    private static void AssertEquivalentCatalogs(LLamaProvider expected, LLamaProvider actual)
    {
        Assert.HasCount(expected.SupportedModels.Count, actual.SupportedModels);
        Assert.HasCount(expected.SupportedEmbeddingModels.Count, actual.SupportedEmbeddingModels);
        Assert.HasCount(expected.SupportedRerankingModels.Count, actual.SupportedRerankingModels);
        foreach ((IModelInfo first, IModelInfo second) in expected.SupportedModels.Concat(expected.SupportedEmbeddingModels).Concat(expected.SupportedRerankingModels)
                     .Zip(actual.SupportedModels.Concat(actual.SupportedEmbeddingModels).Concat(actual.SupportedRerankingModels)))
        {
            Assert.AreEqual(first.Publisher, second.Publisher);
            Assert.AreEqual(first.Id, second.Id);
            Assert.AreEqual(first.Name, second.Name);
            Assert.AreEqual(first.ContextLength, second.ContextLength);
            Assert.AreEqual(first.MaxTokens, second.MaxTokens);
            Assert.AreEqual(first.Operations, second.Operations);
            Assert.AreEqual(first.Features, second.Features);
            Assert.AreEqual(first.Reasoning, second.Reasoning);
            Assert.AreEqual(first.InputModality, second.InputModality);
            Assert.AreEqual(first.OutputModality, second.OutputModality);
            Assert.AreEqual(JsonSerializer.Serialize(first.Properties), JsonSerializer.Serialize(second.Properties));
            if (first is IEmbeddingModelInfo embedding)
            {
                Assert.IsInstanceOfType<IEmbeddingModelInfo>(second);
                Assert.AreEqual(embedding.DefaultDimensions, ((IEmbeddingModelInfo)second).DefaultDimensions);
                Assert.AreEqual(embedding.SupportsDimensionReduction, ((IEmbeddingModelInfo)second).SupportsDimensionReduction);
            }
        }
    }

    private static void AssertOverrideCatalog(LLamaProvider provider, LLamaModelOptions options)
    {
        Assert.HasCount(options.Operations == ModelOperations.Chat ? 1 : 0, provider.SupportedModels);
        Assert.HasCount(options.Operations == ModelOperations.Embeddings ? 1 : 0, provider.SupportedEmbeddingModels);
        IModelInfo? model = provider.SupportedModels.Concat(provider.SupportedEmbeddingModels).SingleOrDefault();
        if (model is not null)
        {
            Assert.AreEqual(options.Operations, Options(model).Operations);
            Assert.AreEqual(options.EmbeddingDimensions, Options(model).EmbeddingDimensions);
        }

        if (model is IEmbeddingModelInfo embedding) Assert.AreEqual(options.EmbeddingDimensions, embedding.DefaultDimensions);
    }

    private static void WriteSidecar(string modelPath, string operation, int? dimensions) =>
        File.WriteAllText(modelPath + ".simulacrum.json", JsonSerializer.Serialize(new
        {
            schemaVersion = 1, operations = operation, embeddingDimensions = dimensions
        }));

    private static FileStream Lock(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.None);

    private static string CachePath(GgufTestFiles files) => Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();

    private static LLamaModelOptions Options(IModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];

    private static LLamaProviderOptions Override(GgufTestFiles files, string path, LLamaModelOptions options) => new()
    {
        ModelsDirectoryPath = files.DirectoryPath,
        ModelOverrides = new Dictionary<string, LLamaModelOptions> { [path] = options }
    };

    private static LLamaProvider Create(GgufTestFiles files, LLamaProviderOptions? options = null) =>
        new(options ?? new LLamaProviderOptions { ModelsDirectoryPath = files.DirectoryPath },
            (_, _, _) => throw new AssertFailedException("Cache restoration must not create a native chat client."), files.CacheDirectory);
}
