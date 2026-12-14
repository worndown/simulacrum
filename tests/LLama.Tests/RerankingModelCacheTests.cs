using System.Text.Json;
using System.Text.Json.Nodes;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;
using static Simulacrum.AI.LLama.Tests.RerankingDiscoveryTests;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingModelCacheTests
{
    [TestMethod]
    [DataRow("number")]
    [DataRow("array")]
    [DataRow("empty")]
    public void RankPooling_WithInvalidTemplateOrLabelsStillDiscoversAndPreservesMarkers(string kind)
    {
        using GgufTestFiles files = new();
        GgufEntry template = kind switch
        {
            "number" => Int("tokenizer.chat_template.rerank", 123),
            "array" => StringArray("tokenizer.chat_template.rerank", Template),
            _ => String("tokenizer.chat_template.rerank", "")
        };
        files.Model(architecture: "qwen3", additionalMetadata:
            [Int("qwen3.pooling_type", 4), template, String("qwen3.classifier.output_labels", "[\"yes\",\"no\"]"),
             Int("qwen3.embedding_length_out", -1)]);
        using LLamaProvider cold = Create(files);
        WithLockedInputs(files, () =>
        {
            using LLamaProvider warm = Create(files);
            AssertEquivalent(cold, warm);
            IRerankingModelInfo model = OnlyReranker(warm);
            Assert.AreEqual("rank-pooling", model.Properties!["llama.reranking_detection"]);
            Assert.AreEqual(string.Empty, model.Properties["tokenizer.chat_template.rerank"]);
            Assert.AreEqual(string.Empty, model.Properties["qwen3.classifier.output_labels"]);
            Assert.AreEqual("-1", model.Properties["qwen3.embedding_length_out"]);
        });
    }

    [TestMethod]
    public void ObservedQwen3Metadata_RestoresThreeRerankersWithoutReadingInputsOrLoadingWeights()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        foreach (string size in new[] { "0.6", "4", "8" })
        {
            WriteQwen(files, $"qwen/Qwen3-Reranker-{size}B/Qwen3-Reranker-{size}B-BF16.gguf", $"Qwen3 Reranker {size}B");
        }

        using LLamaProvider cold = Create(files);
        Assert.HasCount(1, cold.SupportedModels);
        Assert.HasCount(1, cold.SupportedEmbeddingModels);
        Assert.HasCount(3, cold.SupportedRerankingModels);
        AssertQwenCatalog(cold);
        string cachePath = CachePath(files);
        string cache = File.ReadAllText(cachePath);
        DateTime lastWrite = File.GetLastWriteTimeUtc(cachePath);
        JsonNode envelope = JsonNode.Parse(cache)!;
        Assert.AreEqual(1, envelope["version"]!.GetValue<int>());
        Assert.AreEqual(7, envelope["payload"]!["version"]!.GetValue<int>());
        WithLockedInputs(files, () =>
        {
            using LLamaProvider warm = Create(files);
            AssertQwenCatalog(warm);
            AssertEquivalent(cold, warm);
            Assert.AreEqual(cache, File.ReadAllText(cachePath));
            Assert.AreEqual(lastWrite, File.GetLastWriteTimeUtc(cachePath));
            foreach (IRerankingModelInfo model in warm.SupportedRerankingModels)
            {
                Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)model.Properties!).Clear());
                Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)model.Properties!["qwen3.classifier.output_labels"]).Clear());
            }

            Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IRerankingModelInfo>)warm.SupportedRerankingModels).Clear());
        });
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(3, false)]
    [DataRow(null, true)]
    [DataRow(2, true)]
    [DataRow(4, true)]
    public void WarmDiscovery_PreservesInferenceSourceAndProjectorSettings(int? pooling, bool explicitOverride)
    {
        using GgufTestFiles files = new();
        List<GgufEntry> entries = [String("tokenizer.chat_template.rerank", Template), StringArray("qwen3.classifier.output_labels", "no", "yes")];
        if (pooling is { } value) entries.Add(Int("qwen3.pooling_type", value));
        string path = files.Model(name: "Qwen3 Reranker", architecture: "qwen3", additionalMetadata: entries.ToArray());
        string projector = files.Projector();
        File.WriteAllText(path + ".simulacrum.json", JsonSerializer.Serialize(new
        {
            schemaVersion = 1, operations = explicitOverride ? "Reranking" : null,
            toolProfile = "unimplemented", projectorPath = "projector.gguf", enableVision = true
        }));
        using LLamaProvider cold = Create(files);
        WithLockedInputs(files, () =>
        {
            using LLamaProvider warm = Create(files);
            AssertEquivalent(cold, warm);
            IRerankingModelInfo model = OnlyReranker(warm);
            Assert.AreEqual(explicitOverride ? "explicit-override" : "template-and-name", model.Properties!["llama.reranking_detection"]);
            CollectionAssert.AreEqual(new[] { "no", "yes" }, ((IReadOnlyList<string>)model.Properties["qwen3.classifier.output_labels"]).ToArray());
            Assert.AreEqual("unimplemented", Options(model).ToolProfile);
            Assert.AreEqual(projector, Options(model).ProjectorPath);
            Assert.IsTrue(Options(model).EnableVision);
        });
    }

    [TestMethod]
    public void Version4Snapshot_RescansOmittedRankFilesAndMisclassifiedTemplateModels()
    {
        using GgufTestFiles files = new();
        files.Model();
        string rank = WriteQwen(files);
        string fallback = files.Model("fallback.gguf", name: "Qwen3 Reranker", architecture: "qwen3",
            additionalMetadata: [String("tokenizer.chat_template.rerank", Template)]);
        using LLamaProvider cold = Create(files);
        string cachePath = CachePath(files);
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        envelope["payload"]!["version"] = 4;
        JsonArray models = envelope["payload"]!["models"]!.AsArray();
        models.Remove(models.Single(model => model!["model"]!["path"]!.GetValue<string>() == rank));
        JsonNode stale = models.Single(model => model!["model"]!["path"]!.GetValue<string>() == fallback)!;
        stale["configuration"]!["options"]!["operations"] = (int)ModelOperations.Chat;
        stale["configuration"]!.AsObject().Remove("rerankingDetection");
        stale["model"]!["metadata"]!.AsObject().Remove("tokenizer.chat_template.rerank");
        File.WriteAllText(cachePath, envelope.ToJsonString());
        using LLamaProvider restored = Create(files);
        AssertEquivalent(cold, restored);
        Assert.HasCount(2, restored.SupportedRerankingModels);
        Assert.AreEqual(7, JsonNode.Parse(File.ReadAllText(cachePath))!["payload"]!["version"]!.GetValue<int>());
        WithLockedInputs(files, () =>
        {
            using LLamaProvider warm = Create(files);
            AssertEquivalent(restored, warm);
        });
    }

    [TestMethod]
    [DataRow("template")]
    [DataRow("labels")]
    [DataRow("pooling")]
    [DataRow("sidecar")]
    public void ChangedRerankingInputs_InvalidateCacheAndPreservePublishedSnapshot(string change)
    {
        using GgufTestFiles files = new();
        string path = WriteQwen(files);
        using LLamaProvider first = Create(files);
        IReadOnlyList<IRerankingModelInfo> previousModels = first.SupportedRerankingModels;
        string previousCache = File.ReadAllText(CachePath(files));
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        switch (change)
        {
            case "template": WriteQwen(files, template: Template + "changed"); break;
            case "labels": WriteQwen(files, labels: ["no", "yes"]); break;
            case "pooling": WriteQwen(files, pooling: 2); break;
            case "sidecar":
                File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"operations":"None"}""");
                break;
        }

        File.SetLastWriteTimeUtc(path, stamp.AddSeconds(2));
        using LLamaProvider second = Create(files);
        Assert.AreNotEqual(previousCache, File.ReadAllText(CachePath(files)));
        Assert.HasCount(change == "sidecar" ? 0 : 1, second.SupportedRerankingModels);
        Assert.HasCount(1, previousModels);
        Assert.AreEqual(Template, previousModels.Single().Properties!["tokenizer.chat_template.rerank"]);
        CollectionAssert.AreEqual(new[] { "yes", "no" }, ((IReadOnlyList<string>)previousModels.Single().Properties!["qwen3.classifier.output_labels"]).ToArray());
        if (change == "template") Assert.AreEqual(Template + "changed", second.SupportedRerankingModels.Single().Properties!["tokenizer.chat_template.rerank"]);
        if (change == "labels") CollectionAssert.AreEqual(new[] { "no", "yes" }, ((IReadOnlyList<string>)second.SupportedRerankingModels.Single().Properties!["qwen3.classifier.output_labels"]).ToArray());
        if (change == "pooling") Assert.AreEqual("template-and-name", second.SupportedRerankingModels.Single().Properties!["llama.reranking_detection"]);
        WithLockedInputs(files, () =>
        {
            using LLamaProvider warm = Create(files);
            AssertEquivalent(second, warm);
        });
    }

    [TestMethod]
    public void OperationOverrides_HaveSeparateWarmScopesAndCanonicalPathIdentity()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("model.gguf", architecture: "qwen3", pooling: 1);
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings, ModelOperations.Reranking, ModelOperations.None })
        {
            using LLamaProvider cold = Create(files, new() { Operations = operation }, "./model.gguf");
        }

        Assert.HasCount(4, Directory.GetFiles(files.CacheDirectory, "*.models.json"));
        WithLockedInputs(files, () =>
        {
            foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings, ModelOperations.Reranking, ModelOperations.None })
            {
                using LLamaProvider warm = Create(files, new() { Operations = operation }, OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path);
                Assert.HasCount(operation == ModelOperations.Chat ? 1 : 0, warm.SupportedModels);
                Assert.HasCount(operation == ModelOperations.Embeddings ? 1 : 0, warm.SupportedEmbeddingModels);
                Assert.HasCount(operation == ModelOperations.Reranking ? 1 : 0, warm.SupportedRerankingModels);
            }
        });
        Assert.HasCount(4, Directory.GetFiles(files.CacheDirectory, "*.models.json"));
    }

    [TestMethod]
    public void DuplicateFilenamesAndCaseOnlyRename_PreservePathIdentityInWarmCatalog()
    {
        using GgufTestFiles files = new();
        string first = WriteQwen(files, "one/same.gguf");
        string second = WriteQwen(files, "two/same.gguf");
        using LLamaProvider cold = Create(files);
        Assert.HasCount(2, cold.SupportedRerankingModels.Where(model => model.Id == "same").ToArray());
        DateTime stamp = File.GetLastWriteTimeUtc(first);
        string renamed = Path.Combine(files.DirectoryPath, "one", "SAME.gguf");
        string intermediate = Path.Combine(files.DirectoryPath, "one", "moving.gguf");
        File.Move(first, intermediate);
        File.Move(intermediate, renamed);
        File.SetLastWriteTimeUtc(renamed, stamp);
        using LLamaProvider refreshed = Create(files);
        Assert.AreEqual("SAME", refreshed.SupportedRerankingModels.Single(model => (string)model.Properties!["path"] != second).Id);
        WithLockedInputs(files, () =>
        {
            using LLamaProvider warm = Create(files);
            AssertEquivalent(refreshed, warm);
        });
    }

    internal static string WriteQwen(GgufTestFiles files, string path = "model.gguf", string name = "Qwen3 Reranker 0.6B",
        string template = Template, string[]? labels = null, int pooling = 4) =>
        files.Model(path, name: name, architecture: "qwen3", contextLength: 40960, additionalMetadata:
        [String("general.basename", "Qwen3-Reranker"), Int("qwen3.pooling_type", pooling),
         String("tokenizer.chat_template.rerank", template), StringArray("qwen3.classifier.output_labels", labels ?? ["yes", "no"])]);

    private static void AssertQwenCatalog(LLamaProvider provider)
    {
        foreach (IRerankingModelInfo model in provider.SupportedRerankingModels)
        {
            Assert.AreEqual(40960, model.ContextLength);
            Assert.AreEqual(Template, model.Properties!["tokenizer.chat_template.rerank"]);
            Assert.AreEqual("rank-pooling", model.Properties["llama.reranking_detection"]);
            Assert.AreEqual("4", model.Properties["qwen3.pooling_type"]);
            CollectionAssert.AreEqual(new[] { "yes", "no" }, ((IReadOnlyList<string>)model.Properties["qwen3.classifier.output_labels"]).ToArray());
        }
    }

    private static void AssertEquivalent(LLamaProvider expected, LLamaProvider actual) =>
        Assert.AreEqual(CatalogJson(expected), CatalogJson(actual));

    private static string CatalogJson(LLamaProvider provider) => JsonSerializer.Serialize(
        provider.SupportedModels.Concat(provider.SupportedEmbeddingModels).Concat(provider.SupportedRerankingModels)
            .Select(model => new { model.Id, model.Name, model.Publisher, model.ContextLength, model.Operations, model.Properties }));

    private static string CachePath(GgufTestFiles files) => Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();

    private static void WithLockedInputs(GgufTestFiles files, Action action)
    {
        List<FileStream> locks = Directory.GetFiles(files.DirectoryPath, "*.gguf", SearchOption.AllDirectories)
            .Concat(Directory.GetFiles(files.DirectoryPath, "*.simulacrum.json", SearchOption.AllDirectories))
            .Select(path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
        try { action(); }
        finally { foreach (FileStream stream in locks) stream.Dispose(); }
    }
}
