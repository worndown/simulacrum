using Simulacrum.AI.Clients.LLama;
using Simulacrum.AI.Core;
using Simulacrum.AI.Providers.LLama;
using static Simulacrum.AI.LLama.Tests.GgufTestFiles;

namespace Simulacrum.AI.LLama.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingDiscoveryTests
{
    [TestMethod]
    [DataRow("bert", 1)]
    [DataRow("bert", 2)]
    [DataRow("bert", 3)]
    [DataRow("nomic-bert", 1)]
    [DataRow("nomic-bert", 2)]
    [DataRow("nomic-bert", 3)]
    [DataRow("jina-bert-v2", 1)]
    [DataRow("jina-bert-v2", 2)]
    [DataRow("jina-bert-v2", 3)]
    public async Task PooledEncoders_PublishOnlyEmbeddingDescriptorsWithoutNativeLoading(string architecture, int pooling)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("renamed.GGUF", architecture, outputDimensions: 384, pooling: pooling);
        using LLamaModelProvider provider = files.Discover();
        IModelProvider entryPoint = provider;
        Assert.IsEmpty((await entryPoint.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        ModelInfo model = (await entryPoint.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.IsInstanceOfType<ModelInfo>(model);
        Assert.IsTrue(model.Supports(ModelOperations.Embeddings) == true);
        Assert.AreEqual("renamed", model.Id);
        Assert.AreEqual("Test Model : BF16", model.Name);
        Assert.AreEqual(ModelPublishers.Unknown, model.Publisher);
        Assert.AreEqual(512, model.ContextLength!.Value);
        Assert.AreEqual(384, model.Embedding!.DefaultDimensions!.Value);
        Assert.IsTrue(model.Embedding?.SupportsDimensionReduction);
        Assert.IsNull(model.MaxOutputTokens);
        Assert.IsTrue(model.Capabilities.Functions == false);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Vector, model.OutputModality);
        Assert.AreEqual(architecture, model.Properties!["arch"]);
        Assert.AreEqual(path, model.Properties["path"]);
        Assert.AreEqual("768", model.Properties[$"{architecture}.embedding_length"]);
        Assert.AreEqual("384", model.Properties[$"{architecture}.embedding_length_out"]);
        Assert.AreEqual(pooling.ToString(), model.Properties[$"{architecture}.pooling_type"]);
        Assert.AreEqual("False", model.Properties[$"{architecture}.attention.causal"]);
        Assert.AreEqual(ModelOperations.Embeddings, Options(model).Operations);
        Assert.AreEqual(384, Options(model).EmbeddingDimensions);
        Assert.IsNull(Options(model).ProjectorPath);
        LLamaCapability image = LLamaModelCapabilities.GetReport(model).Image;
        Assert.AreEqual(LLamaSupportState.Unknown, image.ModelSupport);
        Assert.IsFalse(image.IsSupported);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)model.Properties).Clear());
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<ModelInfo>)entryPoint.GetModelsAsync().GetAwaiter().GetResult().Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray()).Clear());
    }

    [TestMethod]
    [DataRow(3, false)]
    [DataRow(64, false)]
    [DataRow(65, true)]
    public async Task DimensionReduction_UsesResolvedWidthOnRepeatedDiscovery(int dimensions, bool expectedSupport)
    {
        using GgufTestFiles files = new();
        files.Embedding(outputDimensions: dimensions);
        using LLamaModelProvider first = files.Discover();
        using LLamaModelProvider second = files.Discover();

        Assert.AreEqual(dimensions, (await first.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(expectedSupport, (await first.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding?.SupportsDimensionReduction);
        Assert.AreEqual(dimensions, (await second.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(expectedSupport, (await second.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding?.SupportsDimensionReduction);
    }

    [TestMethod]
    [DataRow("bert")]
    [DataRow("nomic-bert")]
    [DataRow("jina-bert-v2")]
    public async Task IncompleteEncoders_NeverFallBackToChat(string architecture)
    {
        using GgufTestFiles files = new();
        files.Embedding("hidden-only.gguf", architecture, pooling: null);
        files.Embedding("token-pooling.gguf", architecture, pooling: 0);
        files.Embedding("unknown-pooling.gguf", architecture, pooling: 99);
        files.Embedding("missing-dimensions.gguf", architecture, dimensions: null);
        files.Embedding("zero-dimensions.gguf", architecture, dimensions: 0);
        files.Embedding("negative-dimensions.gguf", architecture, dimensions: -1);
        files.Embedding("zero-context.gguf", architecture, contextLength: 0);
        files.Embedding("negative-context.gguf", architecture, contextLength: -1);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("qwen3")]
    [DataRow("mistral3")]
    [DataRow("unfamiliar")]
    public async Task IncompletePooledDecoders_NeverFallBackToChat(string architecture)
    {
        using GgufTestFiles files = new();
        files.Embedding("missing-width.gguf", architecture, dimensions: null);
        files.Embedding("zero-width.gguf", architecture, dimensions: 0);
        files.Embedding("negative-width.gguf", architecture, dimensions: -1);
        files.Embedding("zero-context.gguf", architecture, contextLength: 0);
        files.Embedding("negative-context.gguf", architecture, contextLength: -1);
        files.Write("missing-context.gguf", String("general.architecture", architecture),
            Int($"{architecture}.embedding_length", 768), Int($"{architecture}.pooling_type", 1));
        files.Write("missing-architecture.gguf", Int($"{architecture}.context_length", 512),
            Int($"{architecture}.embedding_length", 768), Int($"{architecture}.pooling_type", 1));
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        using LLamaModelProvider dimensionsOnly = files.Discover(new LLamaModelOptions { EmbeddingDimensions = 256 }, "missing-width.gguf");
        Assert.IsEmpty((await dimensionsOnly.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreEqual(256, (await dimensionsOnly.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("2147483648")]
    [DataRow("18446744073709551615")]
    [DataRow("1.5")]
    [DataRow("invalid")]
    [DataRow("")]
    public async Task InvalidDeclaredOutputWidth_DoesNotFallBackToHiddenWidth(string width)
    {
        using GgufTestFiles files = new();
        files.Model(architecture: "qwen3", additionalMetadata:
        [Int("qwen3.embedding_length", 768), String("qwen3.embedding_length_out", width), Int("qwen3.pooling_type", 1)]);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = ModelOperations.Embeddings }));
        Assert.Contains("model.gguf", error.Message);
        Assert.Contains("dimensions", error.Message);
        using LLamaModelProvider overridden = files.Discover(new LLamaModelOptions
        {
            Operations = ModelOperations.Embeddings, EmbeddingDimensions = 256
        });
        Assert.AreEqual(256, (await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
    }

    [TestMethod]
    public async Task ArrayOutputWidth_IsAnInvalidDeclarationDespiteValidHiddenWidth()
    {
        using GgufTestFiles files = new();
        files.Model(architecture: "qwen3", additionalMetadata:
        [
            Int("qwen3.embedding_length", 768), Int("qwen3.pooling_type", 1),
            new GgufEntry("qwen3.embedding_length_out", 9, writer =>
            {
                writer.Write(4u);
                writer.Write(1UL);
                writer.Write(384u);
            })
        ]);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
    }

    [TestMethod]
    [DataRow("qwen3.context_length")]
    [DataRow("qwen3.embedding_length")]
    [DataRow("qwen3.embedding_length_out")]
    [DataRow("qwen3.pooling_type")]
    public async Task OverflowedNumericMetadata_IsNotTruncatedOrInferred(string key)
    {
        using GgufTestFiles files = new();
        GgufEntry[] entries =
        [String("general.architecture", "qwen3"), Int("qwen3.context_length", 512),
            Int("qwen3.embedding_length", 768), Int("qwen3.pooling_type", 1)];
        files.Write("overflow.gguf", entries.Where(e => e.Key != key)
            .Append(new GgufEntry(key, 10, writer => writer.Write(ulong.MaxValue))).ToArray());
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("llama", 1, true)]
    [DataRow("llama", 2, false)]
    [DataRow("llama", 3, null)]
    [DataRow("unfamiliar", 1, null)]
    [DataRow("unfamiliar", 2, true)]
    [DataRow("unfamiliar", 3, false)]
    public async Task SequencePooling_ClassifiesAnyArchitectureRegardlessOfNameTemplateOrCausality(
        string architecture, int pooling, bool? causal)
    {
        using GgufTestFiles files = new();
        List<GgufEntry> entries = [Int($"{architecture}.embedding_length", 768), Int($"{architecture}.pooling_type", pooling)];
        if (causal is { } attention) entries.Add(Bool($"{architecture}.attention.causal", attention));
        files.Model(architecture: architecture, additionalMetadata: entries.ToArray());
        using LLamaModelProvider automatic = files.Discover();
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        ModelInfo model = (await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual(768, model.Embedding!.DefaultDimensions!.Value);
        if (causal is not null) Assert.AreEqual(causal.ToString(), model.Properties![$"{architecture}.attention.causal"]);
        else Assert.IsFalse(model.Properties!.ContainsKey($"{architecture}.attention.causal"));
        using LLamaModelProvider dimensionsOnly = files.Discover(new LLamaModelOptions { EmbeddingDimensions = 256 });
        Assert.IsEmpty((await dimensionsOnly.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreEqual(256, (await dimensionsOnly.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
        using LLamaModelProvider explicitChat = files.Discover(new LLamaModelOptions { Operations = ModelOperations.Chat });
        Assert.HasCount(1, (await explicitChat.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await explicitChat.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("Nemotron-3-Embed-1B", "mistral3", 1, 2048)]
    [DataRow("Nemotron-3-Embed-8B", "mistral3", 1, 4096)]
    [DataRow("Qwen3-Embedding-0.6B", "qwen3", 3, 1024)]
    [DataRow("Qwen3-Embedding-4B", "qwen3", 3, 2560)]
    [DataRow("Qwen3-Embedding-8B", "qwen3", 3, 4096)]
    public async Task LocalDecoderEmbeddingMetadata_ResolvesHiddenWidthWithoutOverrides(
        string name, string architecture, int pooling, int dimensions)
    {
        using GgufTestFiles files = new();
        files.Model(name + ".gguf", name: name, template: null, architecture: architecture,
            additionalMetadata: [Int($"{architecture}.embedding_length", dimensions), Int($"{architecture}.pooling_type", pooling)]);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual(dimensions, model.Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(dimensions, Options(model).EmbeddingDimensions);
        Assert.IsFalse(model.Properties!.ContainsKey($"{architecture}.embedding_length_out"));
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow(0, false)]
    [DataRow(null, null)]
    [DataRow(0, null)]
    public async Task OrdinaryDecoders_HiddenWidthAndDimensionsAloneRetainChatFallback(int? pooling, bool? causal)
    {
        using GgufTestFiles files = new();
        files.Embedding("model.gguf", architecture: "qwen3", pooling: pooling, causal: causal);
        using LLamaModelProvider automatic = files.Discover();
        Assert.IsTrue((await automatic.GetModelsAsync()).Single(model => model.Supports(ModelOperations.Chat) == true).Supports(ModelOperations.Chat) == true);
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        using LLamaModelProvider dimensionsOnly = files.Discover(new LLamaModelOptions { EmbeddingDimensions = 256 });
        Assert.HasCount(1, (await dimensionsOnly.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await dimensionsOnly.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("-1")]
    [DataRow("5")]
    [DataRow("99")]
    [DataRow("2147483648")]
    [DataRow("18446744073709551615")]
    [DataRow("1.5")]
    [DataRow("invalid")]
    [DataRow("")]
    public async Task InvalidDeclaredPooling_NeverFallsBackToChatButAllowsExplicitOperations(string pooling)
    {
        using GgufTestFiles files = new();
        files.Model(additionalMetadata: [Int("llama.embedding_length", 768), String("llama.pooling_type", pooling)]);
        using LLamaModelProvider automatic = files.Discover();
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            using LLamaModelProvider overridden = files.Discover(new LLamaModelOptions { Operations = operation });
            Assert.HasCount(operation == ModelOperations.Chat ? 1 : 0, (await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
            Assert.HasCount(operation == ModelOperations.Embeddings ? 1 : 0, (await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        }
    }

    [TestMethod]
    [DataRow(6u)]
    [DataRow(12u)]
    [DataRow(9u)]
    public async Task FractionalAndArrayPooling_AreInvalidDeclarations(uint type)
    {
        using GgufTestFiles files = new();
        files.Model(additionalMetadata:
        [
            Int("llama.embedding_length", 768), new GgufEntry("llama.pooling_type", type, writer =>
            {
                if (type == 6) writer.Write(1.5f);
                else if (type == 12) writer.Write(1.5);
                else
                {
                    writer.Write(4u);
                    writer.Write(1UL);
                    writer.Write(1u);
                }
            })
        ]);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("name", "embed", true)]
    [DataRow("name", "Model_EMBEDDING-v1", true)]
    [DataRow("name", "Model / Embeddings (v1)", true)]
    [DataRow("basename", "embedding", true)]
    [DataRow("basename", "Model.Embed.v1", true)]
    [DataRow("basename", "模型 EMBEDDINGS 🦙", true)]
    [DataRow("filename", "EMBED", true)]
    [DataRow("filename", "Model-Embedding-Q8_0", true)]
    [DataRow("filename", "Model_embeddings_v1", true)]
    [DataRow("name", "embedded", false)]
    [DataRow("basename", "MyEmbeddingModel", false)]
    [DataRow("filename", "embeddings2", false)]
    [DataRow("name", "preembed", false)]
    [DataRow("basename", "embedding模型", false)]
    public async Task EmbeddingNameHints_MatchIndependentDelimitedTokens(string source, string hint, bool excluded)
    {
        using GgufTestFiles files = new();
        foreach (int? pooling in new int?[] { null, 0 })
        {
            List<GgufEntry> entries = [Int("llama.embedding_length", 768)];
            if (source == "basename") entries.Add(String("general.basename", hint));
            if (pooling is { } type) entries.Add(Int("llama.pooling_type", type));
            files.Model(source == "filename" ? hint + ".gguf" : "model.gguf",
                name: source == "name" ? hint : "Ordinary Model", additionalMetadata: entries.ToArray());
            using LLamaModelProvider provider = files.Discover();
            Assert.HasCount(excluded ? 0 : 1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
            Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        }
    }

    [TestMethod]
    public async Task ParentDirectoriesAndBaseModelNames_DoNotSupplyEmbeddingHints()
    {
        using GgufTestFiles files = new();
        files.Model("embedding/embeddings/embed/model.gguf", additionalMetadata:
        [String("general.base_model.0.name", "Embedding"), String("general.base_model.0.basename", "Embed"),
            Int("llama.embedding_length", 768)]);
        using LLamaModelProvider provider = files.Discover();
        Assert.HasCount(1, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        IReadOnlyDictionary<string, string> metadata = new Dictionary<string, string>
        {
            ["general.architecture"] = "llama", ["llama.context_length"] = "512",
            ["general.base_model.0.name"] = "Embedding", ["general.base_model.0.basename"] = "Embed"
        };
        Assert.AreEqual(ModelOperations.Chat, LLamaModel.Classify(new GgufModelFile("model.gguf", metadata), new()).Operations);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(0)]
    public async Task NameOnlyHints_RequireOperationOverridesEvenWithDimensionOverrides(int? pooling)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("Qwen-Embedding.gguf", architecture: "qwen3", pooling: pooling);
        using LLamaModelProvider automatic = files.Discover(new LLamaModelOptions { EmbeddingDimensions = 256 }, path);
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            using LLamaModelProvider overridden = files.Discover(new LLamaModelOptions { Operations = operation }, path);
            Assert.HasCount(operation == ModelOperations.Chat ? 1 : 0, (await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
            Assert.HasCount(operation == ModelOperations.Embeddings ? 1 : 0, (await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
            File.WriteAllText(path + ".simulacrum.json", $$"""{"schemaVersion":1,"operations":"{{operation}}"}""");
            using LLamaModelProvider sidecar = files.Discover();
            Assert.HasCount((await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Count(), (await sidecar.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
            Assert.HasCount((await overridden.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Count(), (await sidecar.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        }
    }

    [TestMethod]
    [DataRow(null, null, 256, 256)]
    [DataRow(768, null, null, 768)]
    [DataRow(768, 384, null, 384)]
    [DataRow(768, 384, 256, 256)]
    public async Task ExplicitEmbeddingDimensions_UseOverrideThenOutputThenHiddenWidth(
        int? hidden, int? output, int? configured, int expected)
    {
        using GgufTestFiles files = new();
        files.Embedding("model.gguf", architecture: "llama", dimensions: hidden, outputDimensions: output, pooling: null);
        using LLamaModelProvider provider = files.Discover(new LLamaModelOptions
        {
            Operations = ModelOperations.Embeddings, EmbeddingDimensions = configured
        });
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual(expected, model.Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(expected, Options(model).EmbeddingDimensions);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
    }

    [TestMethod]
    [DataRow("bert")]
    [DataRow("llama")]
    public async Task RankPooling_PublishesOnlyRerankersAndRejectsChatAndEmbeddingOverrides(string architecture)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("model.gguf", architecture, pooling: 4);
        using LLamaModelProvider automatic = files.Discover();
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(1, (await automatic.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = operation, EmbeddingDimensions = 256 }));
            Assert.Contains(path, error.Message);
            Assert.Contains("Rank pooling", error.Message);
        }

        using LLamaModelProvider excluded = files.Discover(new LLamaModelOptions { Operations = ModelOperations.None });
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
    }

    [TestMethod]
    public async Task SidecarAndProgrammaticFields_HaveIndependentPrecedence()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("nested/model.gguf", architecture: "llama", outputDimensions: 384);
        File.WriteAllText(path + ".simulacrum.json",
            """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":128}""");
        using LLamaModelProvider inherited = files.Discover();
        Assert.AreEqual(128, (await inherited.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);

        using LLamaModelProvider widthOverride = files.Discover(new LLamaModelOptions { EmbeddingDimensions = 256 }, "nested/./model.gguf");
        Assert.AreEqual(ModelOperations.Embeddings, Options((await widthOverride.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single()).Operations);
        Assert.AreEqual(256, (await widthOverride.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);

        using LLamaModelProvider operationOverride = files.Discover(new LLamaModelOptions { Operations = ModelOperations.Chat }, path);
        Assert.IsEmpty((await operationOverride.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.AreEqual(128, Options((await operationOverride.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single()).EmbeddingDimensions);

        using LLamaModelProvider both = files.Discover(new LLamaModelOptions
        {
            Operations = ModelOperations.Embeddings, EmbeddingDimensions = 512
        }, path);
        Assert.AreEqual(512, (await both.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value);
        using LLamaModelProvider excluded = files.Discover(new LLamaModelOptions { Operations = ModelOperations.None }, path);
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
    }

    [TestMethod]
    [DataRow("None", 0, 0)]
    [DataRow("Chat", 1, 0)]
    [DataRow("Embeddings", 0, 1)]
    [DataRow("Reranking", 0, 0)]
    public async Task SidecarOperations_AcceptSupportedStringNames(string operation, int chats, int embeddings)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        File.WriteAllText(path + ".simulacrum.json",
            $$"""{"schemaVersion":1,"operations":"{{operation}}","embeddingDimensions":256}""");
        using LLamaModelProvider provider = files.Discover();
        Assert.HasCount(chats, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(embeddings, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        Assert.HasCount(operation == "Reranking" ? 1 : 0, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Reranking) == true).ToArray());
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(6)]
    [DataRow(7)]
    [DataRow(8)]
    public void InvalidProgrammaticOperations_FailWithTheModelPath(int operation)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = (ModelOperations)operation }));
        Assert.Contains(path, error.Message);
        Assert.Contains("operations", error.Message);
    }

    [TestMethod]
    [DataRow(ModelOperations.None, 0)]
    [DataRow(ModelOperations.Chat, -1)]
    [DataRow(ModelOperations.Embeddings, int.MinValue)]
    [DataRow(ModelOperations.Reranking, 0)]
    public void NonpositiveDimensionOverrides_FailForEveryOperation(ModelOperations operation, int dimensions)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = operation, EmbeddingDimensions = dimensions }));
        Assert.Contains(path, error.Message);
        Assert.Contains("embeddingDimensions", error.Message);
    }

    [TestMethod]
    [DataRow("\"Chat, Embeddings\"", "256")]
    [DataRow("\"Unknown\"", "256")]
    [DataRow("\"2\"", "256")]
    [DataRow("0", "256")]
    [DataRow("1", "256")]
    [DataRow("2", "256")]
    [DataRow("\"Embeddings\"", "0")]
    [DataRow("\"Embeddings\"", "-1")]
    [DataRow("\"Embeddings\"", "2147483648")]
    [DataRow("\"Embeddings\"", "\"256\"")]
    public void InvalidSidecarOperationsAndDimensions_FailWithTheAffectedPath(string operation, string dimensions)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        File.WriteAllText(path + ".simulacrum.json",
            $$"""{"schemaVersion":1,"operations":{{operation}},"embeddingDimensions":{{dimensions}}}""");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover());
        Assert.Contains(path, error.Message);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public async Task ExplicitOperations_RequirePositiveContextLength(int contextLength)
    {
        using GgufTestFiles files = new();
        string path = files.Model(contextLength: contextLength);
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = operation, EmbeddingDimensions = 256 }));
            Assert.Contains(path, error.Message);
            Assert.Contains("context length", error.Message);
        }

        using LLamaModelProvider excluded = files.Discover(new LLamaModelOptions { Operations = ModelOperations.None });
        Assert.IsEmpty((await excluded.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
    }

    [TestMethod]
    [DataRow("missing.gguf")]
    [DataRow("invalid.gguf")]
    [DataRow("projector.gguf")]
    public void OverrideTargets_MustBeReadableNonProjectorGgufs(string target)
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Projector();
        File.WriteAllText(Path.Combine(files.DirectoryPath, "invalid.gguf"), "not a GGUF");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = ModelOperations.None }, target));
        Assert.Contains(Path.Combine(files.DirectoryPath, target), error.Message);
        Assert.Contains("readable, non-projector", error.Message);
    }

    [TestMethod]
    public void MissingArchitecture_CannotBeRepairedByDimensionConfiguration()
    {
        using GgufTestFiles files = new();
        string path = files.Write("model.gguf", Int("llama.context_length", 512));
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = ModelOperations.Embeddings, EmbeddingDimensions = 256 }));
        Assert.Contains(path, error.Message);
        Assert.Contains("architecture", error.Message);
    }

    [TestMethod]
    public void OverrideInAnEmptyDirectory_IdentifiesTheMissingPath()
    {
        using GgufTestFiles files = new();
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover(new LLamaModelOptions { Operations = ModelOperations.Embeddings }, "missing.gguf"));
        Assert.Contains(Path.Combine(files.DirectoryPath, "missing.gguf"), error.Message);
    }

    [TestMethod]
    public void ProjectorSidecar_CannotOverrideOperationClassification()
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Projector();
        File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":256}""");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover());
        Assert.Contains(path, error.Message);
        Assert.Contains("non-projector", error.Message);
    }

    [TestMethod]
    public async Task Classification_PrecedesChatSettingsAndAvoidsAmbiguousProjectorPairing()
    {
        using GgufTestFiles files = new();
        files.Model();
        string embedding = files.Embedding("decoder.gguf", architecture: "mistral3", dimensions: 2048);
        string secondEmbedding = files.Embedding("qwen.gguf", architecture: "qwen3", dimensions: 1024, pooling: 3);
        string incomplete = files.Embedding("incomplete.gguf", pooling: null);
        string excluded = files.Model("excluded.gguf");
        files.Embedding("rank.gguf", pooling: 4);
        string projector = files.Projector();
        File.WriteAllText(embedding + ".simulacrum.json",
            """{"schemaVersion":1,"toolProfile":"unimplemented","projectorPath":"projector.gguf","enableVision":true}""");
        foreach (string path in new[] { incomplete, excluded })
        {
            File.WriteAllText(path + ".simulacrum.json",
                $$"""{"schemaVersion":1,"toolProfile":"unimplemented","projectorPath":"missing.gguf","enableVision":true{{(path == excluded ? ",\"operations\":\"None\"" : "")}}}""");
        }

        using LLamaModelProvider provider = files.Discover();
        Assert.IsNull(Options((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single()).ProjectorPath);
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(model => (string)model.Properties!["path"] == embedding);
        Assert.AreEqual("unimplemented", Options(model).ToolProfile);
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.IsTrue(Options(model).EnableVision);
        Assert.IsTrue(model.Supports(ModelOperations.Embeddings) == true);
        Assert.IsNull(Options((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(model => (string)model.Properties!["path"] == secondEmbedding)).ProjectorPath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UniqueEmbeddingPair_ReportsDeclaredModalitiesEvenWhenVisionIsDisabled(bool disabled)
    {
        using GgufTestFiles files = new();
        string embedding = files.Embedding("Nemotron-3.5-Embed-1B-BF16.gguf", architecture: "mistral3", dimensions: 2048);
        string projector = files.Write("mmproj-Nemotron-3.5-Embed-1B-BF16.gguf",
            String("general.architecture", "clip"), String("general.type", "mmproj"),
            Bool("clip.has_vision_encoder", true), Bool("clip.has_audio_encoder", false));
        if (disabled)
        {
            File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"enableVision":false}""");
        }

        using LLamaModelProvider provider = files.Discover();
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.AreEqual(2048, model.Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        LLamaCapabilityReport report = (LLamaCapabilityReport)model.Properties!["llama.capabilities"];
        Assert.AreEqual(LLamaSupportState.Supported, report.Image.ModelSupport);
        Assert.AreEqual(LLamaVerificationStatus.Unverified, report.Image.Verification);
        Assert.IsFalse(report.Image.IsSupported);
        Assert.AreEqual(LLamaSupportState.Unsupported, report.Audio.ModelSupport);
    }

    [TestMethod]
    [DataRow("chat")]
    [DataRow("embedding")]
    [DataRow("projector")]
    public async Task AmbiguousEmbeddingPair_RequiresExplicitProjector(string additionalFile)
    {
        using GgufTestFiles files = new();
        string embedding = files.Embedding();
        files.Projector("first-projector.gguf");
        switch (additionalFile)
        {
            case "chat": files.Model(); break;
            case "embedding": files.Embedding("second-embedding.gguf"); break;
            case "projector": files.Projector("second-projector.gguf"); break;
        }

        using LLamaModelProvider provider = files.Discover();
        ModelInfo model = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(model => (string)model.Properties!["path"] == embedding);
        Assert.IsNull(Options(model).ProjectorPath);
        File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"enableVision":true}""");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => files.Discover());
        Assert.Contains(embedding, error.Message);
        Assert.Contains("enableVision=true", error.Message);
    }

    [TestMethod]
    public async Task DuplicateFilenameIds_RetainDistinctPathsAndDisplayConventions()
    {
        using GgufTestFiles files = new();
        string one = files.Embedding("one/same.gguf");
        string two = files.Model("two/same.gguf", name: null, fileType: null, template: null,
            architecture: "nomic-bert", additionalMetadata:
            [Int("nomic-bert.embedding_length", 1024), Int("nomic-bert.pooling_type", 2),
                String("general.base_model.0.organization", "Embedding Publisher")]);
        using LLamaModelProvider provider = files.Discover();
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        Assert.HasCount(2, (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray());
        ModelInfo first = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(m => (string)m.Properties!["path"] == one);
        ModelInfo second = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single(m => (string)m.Properties!["path"] == two);
        Assert.AreEqual("same", first.Id);
        Assert.AreEqual("same", second.Id);
        Assert.AreEqual("same : GUESSED", second.Name);
        Assert.AreEqual("Embedding Publisher", second.Publisher);
        Assert.AreEqual(1024, second.Embedding!.DefaultDimensions!.Value);
    }

    [TestMethod]
    public async Task FailedConfigurationRefresh_PreservesBothCatalogs()
    {
        using GgufTestFiles files = new();
        files.Model();
        string embedding = files.Embedding();
        using LLamaModelProvider provider = files.Discover();
        IReadOnlyList<ModelInfo> chatsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> chats = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> embeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> embeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();
        File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":0}""");
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None));
        Assert.Contains(embedding, error.Message);
        Assert.AreSame(chatsSnapshot, (await provider.GetModelsAsync()));
        Assert.AreSame(embeddingsSnapshot, (await provider.GetModelsAsync()));
    }

    [TestMethod]
    public async Task SidecarOperationRefresh_ReplacesBothCatalogsAndRetainsPreviousCollections()
    {
        using GgufTestFiles files = new();
        string chat = files.Model();
        string embedding = files.Embedding();
        using LLamaModelProvider provider = files.Discover();
        IReadOnlyList<ModelInfo> chatsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> chats = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray();
        IReadOnlyList<ModelInfo> embeddingsSnapshot = (await provider.GetModelsAsync());
        IReadOnlyList<ModelInfo> embeddings = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).ToArray();
        File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"operations":"None"}""");
        File.WriteAllText(chat + ".simulacrum.json", """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":256}""");
        await provider.GetModelsAsync(refresh: true, cancellationToken: CancellationToken.None);
        Assert.IsEmpty((await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).ToArray());
        ModelInfo current = (await provider.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual(chat, current.Properties!["path"]);
        Assert.AreEqual(256, current.Embedding!.DefaultDimensions!.Value);
        Assert.HasCount(1, chats);
        Assert.HasCount(1, embeddings);
        Assert.AreEqual(embedding, embeddings[0].Properties!["path"]);
        Assert.AreEqual(768, embeddings[0].Embedding?.DefaultDimensions);
    }

    [TestMethod]
    public async Task IndependentProviders_DiscoverTheSameClassification()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        using LLamaModelProvider first = files.Discover();
        using LLamaModelProvider second = files.Discover();
        Assert.AreEqual((await first.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id, (await second.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Chat) == true).Single().Id);
        ModelInfo rediscovered = (await second.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single();
        Assert.AreEqual((await first.GetModelsAsync()).Where(model => model.Supports(ModelOperations.Embeddings) == true).Single().Embedding!.DefaultDimensions!.Value, rediscovered.Embedding!.DefaultDimensions!.Value);
        Assert.AreEqual(ModelOperations.Embeddings, Options(rediscovered).Operations);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)rediscovered.Properties!).Clear());
    }

    private static LLamaModelOptions Options(ModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];
}
