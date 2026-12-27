using System.Text.Json;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;
using static Simulacrum.AI.LLama.Tests.RerankingDiscoveryTests;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingRediscoveryTests
{
    [TestMethod]
    [DataRow("number")]
    [DataRow("array")]
    [DataRow("empty")]
    public async Task RankPooling_WithInvalidTemplateOrLabelsStillDiscoversAndPreservesMarkers(string kind)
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
        using LLamaModelProvider provider = files.Discover();
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = OnlyReranker(provider);
        Assert.AreEqual("rank-pooling", model.Properties!["llama.reranking_detection"]);
        Assert.AreEqual(string.Empty, model.Properties["tokenizer.chat_template.rerank"]);
        Assert.AreEqual(string.Empty, model.Properties["qwen3.classifier.output_labels"]);
        Assert.AreEqual("-1", model.Properties["qwen3.embedding_length_out"]);
    }

    [TestMethod]
    public async Task ObservedQwen3Metadata_DiscoversThreeRerankersWithoutLoadingWeights()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        foreach (string size in new[] { "0.6", "4", "8" })
        {
            WriteQwen(files, $"qwen/Qwen3-Reranker-{size}B/Qwen3-Reranker-{size}B-BF16.gguf", $"Qwen3 Reranker {size}B");
        }

        using LLamaModelProvider provider = files.Discover();
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        AssertQwenCatalog(provider);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        AssertQwenCatalog(provider);
        foreach (ModelInfo model in (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray())
        {
            Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)model.Properties!).Clear());
            Assert.ThrowsExactly<NotSupportedException>(() => ((IList<string>)model.Properties!["qwen3.classifier.output_labels"]).Clear());
        }

        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ModelInfo>)provider.GetModelsAsync().GetAwaiter().GetResult()).Clear());
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(3, false)]
    [DataRow(null, true)]
    [DataRow(2, true)]
    [DataRow(4, true)]
    public async Task RepeatedDiscovery_PreservesInferenceSourceAndProjectorSettings(int? pooling, bool explicitOverride)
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
        using LLamaModelProvider provider = files.Discover();
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        ModelInfo model = OnlyReranker(provider);
        Assert.AreEqual(explicitOverride ? "explicit-override" : "template-and-name", model.Properties!["llama.reranking_detection"]);
        CollectionAssert.AreEqual(new[] { "no", "yes" }, ((IReadOnlyList<string>)model.Properties["qwen3.classifier.output_labels"]).ToArray());
        Assert.AreEqual("unimplemented", Options(model).ToolProfile);
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.IsTrue(Options(model).EnableVision);
    }

    [TestMethod]
    [DataRow("template")]
    [DataRow("labels")]
    [DataRow("pooling")]
    [DataRow("sidecar")]
    public async Task ChangedRerankingInputs_RefreshAndPreservePreviousSnapshot(string change)
    {
        using GgufTestFiles files = new();
        string path = WriteQwen(files);
        using LLamaModelProvider provider = files.Discover();
        IReadOnlyList<ModelInfo> previousModels = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray();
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

        File.SetLastWriteTimeUtc(path, stamp);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.HasCount(change == "sidecar" ? 0 : 1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        Assert.HasCount(1, previousModels);
        Assert.AreEqual(Template, previousModels.Single().Properties!["tokenizer.chat_template.rerank"]);
        CollectionAssert.AreEqual(new[] { "yes", "no" }, ((IReadOnlyList<string>)previousModels.Single().Properties!["qwen3.classifier.output_labels"]).ToArray());
        if (change == "template") Assert.AreEqual(Template + "changed", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Single().Properties!["tokenizer.chat_template.rerank"]);
        if (change == "labels") CollectionAssert.AreEqual(new[] { "no", "yes" }, ((IReadOnlyList<string>)(await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Single().Properties!["qwen3.classifier.output_labels"]).ToArray());
        if (change == "pooling") Assert.AreEqual("template-and-name", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Single().Properties!["llama.reranking_detection"]);
    }

    [TestMethod]
    public async Task DuplicateFilenamesAndCaseOnlyRename_PreservePathIdentityOnRefresh()
    {
        using GgufTestFiles files = new();
        string first = WriteQwen(files, "one/same.gguf");
        string second = WriteQwen(files, "two/same.gguf");
        using LLamaModelProvider provider = files.Discover();
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Where(model => model.Id == "same").ToArray());
        DateTime stamp = File.GetLastWriteTimeUtc(first);
        string renamed = Path.Combine(files.DirectoryPath, "one", "SAME.gguf");
        string intermediate = Path.Combine(files.DirectoryPath, "one", "moving.gguf");
        File.Move(first, intermediate);
        File.Move(intermediate, renamed);
        File.SetLastWriteTimeUtc(renamed, stamp);
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.AreEqual("SAME", (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Single(model => (string)model.Properties!["path"] != second).Id);
    }

    internal static string WriteQwen(GgufTestFiles files, string path = "model.gguf", string name = "Qwen3 Reranker 0.6B",
        string template = Template, string[]? labels = null, int pooling = 4) =>
        files.Model(path, name: name, architecture: "qwen3", contextLength: 40960, additionalMetadata:
        [String("general.basename", "Qwen3-Reranker"), Int("qwen3.pooling_type", pooling),
         String("tokenizer.chat_template.rerank", template), StringArray("qwen3.classifier.output_labels", labels ?? ["yes", "no"])]);

    private static void AssertQwenCatalog(LLamaModelProvider provider)
    {
        Assert.HasCount(3, provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        foreach (ModelInfo model in provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray())
        {
            Assert.AreEqual(40960, model.ContextLength!.Value);
            Assert.AreEqual(Template, model.Properties!["tokenizer.chat_template.rerank"]);
            Assert.AreEqual("rank-pooling", model.Properties["llama.reranking_detection"]);
            Assert.AreEqual("4", model.Properties["qwen3.pooling_type"]);
            CollectionAssert.AreEqual(new[] { "yes", "no" }, ((IReadOnlyList<string>)model.Properties["qwen3.classifier.output_labels"]).ToArray());
        }
    }
}
