using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingDiscoveryTests
{
    internal const string Template = "<|im_start|>system\nJudge relevance.<|im_end|>\nQuery: {query}\nDocument: {document}\n<|im_start|>assistant\n<think>\n\n</think>\n\n";

    [TestMethod]
    [DataRow("bert")]
    [DataRow("nomic-bert")]
    [DataRow("qwen3")]
    [DataRow("llama")]
    public void RankPooling_RequiresNoEmbeddingWidthOrNameHint(string architecture)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("renamed.gguf", architecture, dimensions: null, pooling: 4);
        using LLamaModelProvider provider = files.Discover();
        ModelInfo model = OnlyReranker(provider);
        Assert.AreEqual(path, model.Properties!["path"]);
        Assert.AreEqual(architecture, model.Properties["arch"]);
        Assert.AreEqual("4", model.Properties[$"{architecture}.pooling_type"]);
        Assert.AreEqual("rank-pooling", model.Properties["llama.reranking_detection"]);
        Assert.AreEqual(ModelOperations.Reranking, Options(model).Operations);
        Assert.IsNull(Options(model).EmbeddingDimensions);
        Assert.AreEqual(Modalities.Scalar, model.OutputModality);
    }

    [TestMethod]
    [DataRow("general.name", "Qwen3-RERANKER-0.6B")]
    [DataRow("general.name", "Model.rerank.v1")]
    [DataRow("general.basename", "Qwen3_Reranking_4B")]
    [DataRow("filename", "Reranker-8B")]
    [DataRow("filename", "Model.rerank.v1")]
    public void NamedTemplateAndWholeTokenHint_PrecedeEmbeddingAndChatFallback(string source, string hint)
    {
        foreach (int? pooling in new int?[] { null, 0, 1, 2, 3 })
        {
            using GgufTestFiles files = new();
            List<GgufEntry> entries = [String("tokenizer.chat_template.rerank", Template), Int("qwen3.embedding_length", 1024)];
            if (source != "filename") entries.Add(String(source, hint));
            if (pooling is { } value) entries.Add(Int("qwen3.pooling_type", value));
            files.Model(source == "filename" ? hint + ".gguf" : "renamed.gguf", name: null,
                architecture: "qwen3", additionalMetadata: entries.ToArray());
            using LLamaModelProvider provider = files.Discover();
            ModelInfo model = OnlyReranker(provider);
            Assert.AreEqual("template-and-name", model.Properties!["llama.reranking_detection"]);
            Assert.AreEqual(Template, model.Properties["tokenizer.chat_template.rerank"]);
        }
    }

    [TestMethod]
    [DataRow("name-only")]
    [DataRow("template-only")]
    [DataRow("generic-template-and-name")]
    [DataRow("empty-template-and-name")]
    [DataRow("whitespace-template-and-name")]
    [DataRow("number-template-and-name")]
    [DataRow("bool-template-and-name")]
    [DataRow("array-template-and-name")]
    [DataRow("incidental-name-and-template")]
    [DataRow("parent-name-and-template")]
    [DataRow("base-model-name-and-template")]
    public async Task AmbiguousEvidence_DoesNotFallBackToChat(string scenario)
    {
        foreach (int? pooling in new int?[] { null, 0 })
        {
            using GgufTestFiles files = new();
            List<GgufEntry> entries = [];
            if (pooling is { } value) entries.Add(Int("qwen3.pooling_type", value));
            string name = scenario is "template-only" or "parent-name-and-template" or "base-model-name-and-template"
                ? "Ordinary model" : scenario == "incidental-name-and-template" ? "Rerankable preranker" : "Qwen3 Reranker";
            switch (scenario)
            {
                case "name-only": case "generic-template-and-name": break;
                case "empty-template-and-name": entries.Add(String("tokenizer.chat_template.rerank", "")); break;
                case "whitespace-template-and-name": entries.Add(String("tokenizer.chat_template.rerank", " \r\n\t")); break;
                case "number-template-and-name": entries.Add(Int("tokenizer.chat_template.rerank", 123)); break;
                case "bool-template-and-name": entries.Add(Bool("tokenizer.chat_template.rerank", true)); break;
                case "array-template-and-name": entries.Add(StringArray("tokenizer.chat_template.rerank", Template)); break;
                default: entries.Add(String("tokenizer.chat_template.rerank", Template)); break;
            }

            if (scenario == "base-model-name-and-template") entries.Add(String("general.base_model.0.name", "Qwen3-Reranker"));
            files.Model(scenario == "parent-name-and-template" ? "Reranker/model.gguf" : "model.gguf",
                name: name, architecture: "qwen3", additionalMetadata: entries.ToArray());
            using LLamaModelProvider provider = files.Discover();
            Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
            Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
            Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        }
    }

    [TestMethod]
    [DataRow("Rerankable")]
    [DataRow("preranker")]
    [DataRow("Reranker2")]
    [DataRow("qwen3")]
    public async Task IncidentalAndUnrelatedNames_RetainOrdinaryChatFallback(string name)
    {
        using GgufTestFiles files = new();
        files.Model("Reranker/model.gguf", name: name, architecture: "qwen3",
            additionalMetadata: [String("general.base_model.0.name", "Reranker")]);
        using LLamaModelProvider provider = files.Discover();
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
    }

    [TestMethod]
    [DataRow(ModelOperations.None)]
    [DataRow(ModelOperations.Chat)]
    [DataRow(ModelOperations.Embeddings)]
    [DataRow(ModelOperations.Reranking)]
    public async Task ExplicitOperations_PrecedeTemplateAndNameEvidence(ModelOperations operation)
    {
        using GgufTestFiles files = new();
        string path = files.Model(name: "Qwen3 Reranker", architecture: "qwen3", additionalMetadata:
            [String("tokenizer.chat_template.rerank", Template), Int("qwen3.pooling_type", 1), Int("qwen3.embedding_length", 1024)]);
        using LLamaModelProvider provider = files.Discover(new() { Operations = operation, EmbeddingDimensions = 256 }, path);
        Assert.HasCount(operation == ModelOperations.Chat ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(operation == ModelOperations.Embeddings ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(operation == ModelOperations.Reranking ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        if (operation == ModelOperations.Reranking)
        {
            ModelInfo model = OnlyReranker(provider);
            Assert.AreEqual("explicit-override", model.Properties!["llama.reranking_detection"]);
            Assert.AreEqual(256, Options(model).EmbeddingDimensions);
        }
    }

    [TestMethod]
    public void ExplicitReranking_AcceptsMissingAndRecognizedPoolingWithoutEmbeddingWidths()
    {
        foreach (int? pooling in new int?[] { null, 0, 1, 2, 3, 4 })
        {
            using GgufTestFiles files = new();
            string path = files.Embedding(dimensions: null, pooling: pooling);
            File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"operations":"Reranking"}""");
            using LLamaModelProvider provider = files.Discover();
            Assert.AreEqual("explicit-override", OnlyReranker(provider).Properties!["llama.reranking_detection"]);
        }
    }

    [TestMethod]
    [DataRow("bad")]
    [DataRow("-1")]
    [DataRow("5")]
    [DataRow("2147483648")]
    [DataRow("array")]
    public async Task InvalidPooling_IsExcludedAutomaticallyAndRejectsExplicitReranking(string pooling)
    {
        using GgufTestFiles files = new();
        GgufEntry entry = pooling == "array" ? StringArray("qwen3.pooling_type", "4") : String("qwen3.pooling_type", pooling);
        string path = files.Model(name: "Qwen3 Reranker", architecture: "qwen3", additionalMetadata:
            [entry, String("tokenizer.chat_template.rerank", Template)]);
        using LLamaModelProvider automatic = files.Discover();
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            files.Discover(new() { Operations = ModelOperations.Reranking }, path));
        Assert.Contains(path, error.Message);
        Assert.Contains("pooling_type", error.Message);
    }

    [TestMethod]
    [DataRow("missing-architecture")]
    [DataRow("blank-architecture")]
    [DataRow("missing-context")]
    [DataRow("zero-context")]
    [DataRow("negative-context")]
    [DataRow("invalid-context")]
    public async Task InvalidRequiredMetadata_IsExcludedAutomaticallyAndRejectsExplicitReranking(string scenario)
    {
        using GgufTestFiles files = new();
        List<GgufEntry> entries = [Int("qwen3.pooling_type", 4)];
        if (scenario != "missing-architecture") entries.Add(String("general.architecture", scenario == "blank-architecture" ? " " : "qwen3"));
        if (scenario != "missing-context") entries.Add(String("qwen3.context_length", scenario switch
        {
            "zero-context" => "0", "negative-context" => "-1", "invalid-context" => "not a number", _ => "40960"
        }));
        string path = files.Write("model.gguf", entries.ToArray());
        using LLamaModelProvider automatic = files.Discover();
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            files.Discover(new() { Operations = ModelOperations.Reranking }, path));
        Assert.Contains(path, error.Message);
        Assert.Contains("architecture and positive context length", error.Message);
    }

    [TestMethod]
    public async Task ProgrammaticFields_OverrideSidecarIndependentlyAndByCanonicalPath()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("nested/model.gguf", architecture: "qwen3", pooling: 1);
        string projector = files.Projector();
        File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"operations":"Reranking","embeddingDimensions":128,"toolProfile":"unimplemented","projectorPath":"../projector.gguf","enableVision":true}""");
        string relative = "nested/./model.gguf";
        using LLamaModelProvider inherited = files.Discover(new() { EmbeddingDimensions = 256 }, relative);
        ModelInfo model = OnlyReranker(inherited);
        Assert.AreEqual(256, Options(model).EmbeddingDimensions);
        Assert.AreEqual("unimplemented", Options(model).ToolProfile);
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.IsTrue(Options(model).EnableVision);
        Assert.AreEqual("explicit-override", model.Properties!["llama.reranking_detection"]);
        using LLamaModelProvider embeddings = files.Discover(new()
        {
            Operations = ModelOperations.Embeddings, ProjectorPath = "projector.gguf"
        }, path);
        ModelInfo embedding = (await embeddings.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual(128, embedding.Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(projector, Options(embedding).ProjectorPath);
        Assert.IsEmpty((await embeddings.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        using LLamaModelProvider excluded = files.Discover(new() { Operations = ModelOperations.None },
            OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path);
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
    }

    [TestMethod]
    public async Task Rerankers_CountTowardChatProjectorPairing()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Projector();
        files.Embedding("reranker.gguf", pooling: 4);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsNull(Options((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single()).ProjectorPath);
        Assert.IsNull(Options((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).Single()).ProjectorPath);
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
    }

    [TestMethod]
    public void ProjectorsAndCombinedOperations_RejectRerankingOverrides()
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        string projector = files.Projector();
        foreach (ModelOperations operation in new[]
        {
            ModelOperations.Chat | ModelOperations.Reranking,
            ModelOperations.Embeddings | ModelOperations.Reranking,
            ModelOperations.Chat | ModelOperations.Embeddings | ModelOperations.Reranking
        })
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                files.Discover(new() { Operations = operation }, path));
            Assert.Contains(path, error.Message);
            Assert.Contains("combined flags", error.Message);
        }

        InvalidOperationException projectorError = Assert.ThrowsExactly<InvalidOperationException>(() =>
            files.Discover(new() { Operations = ModelOperations.Reranking }, projector));
        Assert.Contains(projector, projectorError.Message);
    }

    internal static ModelInfo OnlyReranker(LLamaModelProvider provider)
    {
        Assert.IsEmpty(provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty(provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        return provider.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Reranking) == true).Single();
    }

    internal static LLamaModelOptions Options(ModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];
}
