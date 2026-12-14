using System.Text.Json.Nodes;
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
    public void PooledEncoders_PublishOnlyEmbeddingDescriptorsWithoutNativeLoading(string architecture, int pooling)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("renamed.GGUF", architecture, outputDimensions: 384, pooling: pooling);
        using LLamaProvider provider = Create(files);
        IAIProvider entryPoint = provider;
        Assert.IsEmpty(entryPoint.SupportedModels);
        IEmbeddingModelInfo model = entryPoint.SupportedEmbeddingModels.Single();
        Assert.IsInstanceOfType<EmbeddingModelInfo>(model);
        Assert.AreEqual(ModelOperations.Embeddings, ((IModelInfo)model).Operations);
        Assert.AreEqual("renamed", model.Id);
        Assert.AreEqual("Test Model : BF16", model.Name);
        Assert.AreEqual(ModelPublishers.Unknown, model.Publisher);
        Assert.AreEqual(512, model.ContextLength);
        Assert.AreEqual(384, model.DefaultDimensions);
        Assert.IsTrue(model.SupportsDimensionReduction);
        Assert.AreEqual(0, model.MaxTokens);
        Assert.AreEqual(Features.None, model.Features);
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
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<IEmbeddingModelInfo>)entryPoint.SupportedEmbeddingModels).Clear());
    }

    [TestMethod]
    [DataRow(3, false)]
    [DataRow(64, false)]
    [DataRow(65, true)]
    public void DimensionReduction_UsesResolvedWidthOnColdAndWarmDiscovery(int dimensions, bool expectedSupport)
    {
        using GgufTestFiles files = new();
        files.Embedding(outputDimensions: dimensions);
        using LLamaProvider cold = Create(files);
        using LLamaProvider warm = Create(files);

        Assert.AreEqual(dimensions, cold.SupportedEmbeddingModels.Single().DefaultDimensions);
        Assert.AreEqual(expectedSupport, cold.SupportedEmbeddingModels.Single().SupportsDimensionReduction);
        Assert.AreEqual(dimensions, warm.SupportedEmbeddingModels.Single().DefaultDimensions);
        Assert.AreEqual(expectedSupport, warm.SupportedEmbeddingModels.Single().SupportsDimensionReduction);
    }

    [TestMethod]
    [DataRow("bert")]
    [DataRow("nomic-bert")]
    [DataRow("jina-bert-v2")]
    public void IncompleteEncoders_NeverFallBackToChat(string architecture)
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
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
    }

    [TestMethod]
    [DataRow("qwen3")]
    [DataRow("mistral3")]
    [DataRow("unfamiliar")]
    public void IncompletePooledDecoders_NeverFallBackToChat(string architecture)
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
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        using LLamaProvider dimensionsOnly = Create(files, new LLamaModelOptions { EmbeddingDimensions = 256 }, "missing-width.gguf");
        Assert.IsEmpty(dimensionsOnly.SupportedModels);
        Assert.AreEqual(256, dimensionsOnly.SupportedEmbeddingModels.Single().DefaultDimensions);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("2147483648")]
    [DataRow("18446744073709551615")]
    [DataRow("1.5")]
    [DataRow("invalid")]
    [DataRow("")]
    public void InvalidDeclaredOutputWidth_DoesNotFallBackToHiddenWidth(string width)
    {
        using GgufTestFiles files = new();
        files.Model(architecture: "qwen3", additionalMetadata:
        [Int("qwen3.embedding_length", 768), String("qwen3.embedding_length_out", width), Int("qwen3.pooling_type", 1)]);
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            new LLamaModelOptions { Operations = ModelOperations.Embeddings }));
        Assert.Contains("model.gguf", error.Message);
        Assert.Contains("dimensions", error.Message);
        using LLamaProvider overridden = Create(files, new LLamaModelOptions
        {
            Operations = ModelOperations.Embeddings, EmbeddingDimensions = 256
        });
        Assert.AreEqual(256, overridden.SupportedEmbeddingModels.Single().DefaultDimensions);
    }

    [TestMethod]
    public void ArrayOutputWidth_IsAnInvalidDeclarationDespiteValidHiddenWidth()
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
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    [DataRow("qwen3.context_length")]
    [DataRow("qwen3.embedding_length")]
    [DataRow("qwen3.embedding_length_out")]
    [DataRow("qwen3.pooling_type")]
    public void OverflowedNumericMetadata_IsNotTruncatedOrInferred(string key)
    {
        using GgufTestFiles files = new();
        GgufEntry[] entries =
        [String("general.architecture", "qwen3"), Int("qwen3.context_length", 512),
            Int("qwen3.embedding_length", 768), Int("qwen3.pooling_type", 1)];
        files.Write("overflow.gguf", entries.Where(e => e.Key != key)
            .Append(new GgufEntry(key, 10, writer => writer.Write(ulong.MaxValue))).ToArray());
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
    }

    [TestMethod]
    [DataRow("llama", 1, true)]
    [DataRow("llama", 2, false)]
    [DataRow("llama", 3, null)]
    [DataRow("unfamiliar", 1, null)]
    [DataRow("unfamiliar", 2, true)]
    [DataRow("unfamiliar", 3, false)]
    public void SequencePooling_ClassifiesAnyArchitectureRegardlessOfNameTemplateOrCausality(
        string architecture, int pooling, bool? causal)
    {
        using GgufTestFiles files = new();
        List<GgufEntry> entries = [Int($"{architecture}.embedding_length", 768), Int($"{architecture}.pooling_type", pooling)];
        if (causal is { } attention) entries.Add(Bool($"{architecture}.attention.causal", attention));
        files.Model(architecture: architecture, additionalMetadata: entries.ToArray());
        using LLamaProvider automatic = Create(files);
        Assert.IsEmpty(automatic.SupportedModels);
        IEmbeddingModelInfo model = automatic.SupportedEmbeddingModels.Single();
        Assert.AreEqual(768, model.DefaultDimensions);
        if (causal is not null) Assert.AreEqual(causal.ToString(), model.Properties![$"{architecture}.attention.causal"]);
        else Assert.IsFalse(model.Properties!.ContainsKey($"{architecture}.attention.causal"));
        using LLamaProvider dimensionsOnly = Create(files, new LLamaModelOptions { EmbeddingDimensions = 256 });
        Assert.IsEmpty(dimensionsOnly.SupportedModels);
        Assert.AreEqual(256, dimensionsOnly.SupportedEmbeddingModels.Single().DefaultDimensions);
        using LLamaProvider explicitChat = Create(files, new LLamaModelOptions { Operations = ModelOperations.Chat });
        Assert.HasCount(1, explicitChat.SupportedModels);
        Assert.IsEmpty(explicitChat.SupportedEmbeddingModels);
    }

    [TestMethod]
    [DataRow("Nemotron-3-Embed-1B", "mistral3", 1, 2048)]
    [DataRow("Nemotron-3-Embed-8B", "mistral3", 1, 4096)]
    [DataRow("Qwen3-Embedding-0.6B", "qwen3", 3, 1024)]
    [DataRow("Qwen3-Embedding-4B", "qwen3", 3, 2560)]
    [DataRow("Qwen3-Embedding-8B", "qwen3", 3, 4096)]
    public void LocalDecoderEmbeddingMetadata_ResolvesHiddenWidthWithoutOverrides(
        string name, string architecture, int pooling, int dimensions)
    {
        using GgufTestFiles files = new();
        files.Model(name + ".gguf", name: name, template: null, architecture: architecture,
            additionalMetadata: [Int($"{architecture}.embedding_length", dimensions), Int($"{architecture}.pooling_type", pooling)]);
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        IEmbeddingModelInfo model = provider.SupportedEmbeddingModels.Single();
        Assert.AreEqual(dimensions, model.DefaultDimensions);
        Assert.AreEqual(dimensions, Options(model).EmbeddingDimensions);
        Assert.IsFalse(model.Properties!.ContainsKey($"{architecture}.embedding_length_out"));
    }

    [TestMethod]
    [DataRow(null, true)]
    [DataRow(0, false)]
    [DataRow(null, null)]
    [DataRow(0, null)]
    public void OrdinaryDecoders_HiddenWidthAndDimensionsAloneRetainChatFallback(int? pooling, bool? causal)
    {
        using GgufTestFiles files = new();
        files.Embedding("model.gguf", architecture: "qwen3", pooling: pooling, causal: causal);
        using LLamaProvider automatic = Create(files);
        Assert.AreEqual(ModelOperations.Chat, automatic.SupportedModels.Single().Operations);
        Assert.IsEmpty(automatic.SupportedEmbeddingModels);
        using LLamaProvider dimensionsOnly = Create(files, new LLamaModelOptions { EmbeddingDimensions = 256 });
        Assert.HasCount(1, dimensionsOnly.SupportedModels);
        Assert.IsEmpty(dimensionsOnly.SupportedEmbeddingModels);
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
    public void InvalidDeclaredPooling_NeverFallsBackToChatButAllowsExplicitOperations(string pooling)
    {
        using GgufTestFiles files = new();
        files.Model(additionalMetadata: [Int("llama.embedding_length", 768), String("llama.pooling_type", pooling)]);
        using LLamaProvider automatic = Create(files);
        Assert.IsEmpty(automatic.SupportedModels);
        Assert.IsEmpty(automatic.SupportedEmbeddingModels);
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            using LLamaProvider overridden = Create(files, new LLamaModelOptions { Operations = operation });
            Assert.HasCount(operation == ModelOperations.Chat ? 1 : 0, overridden.SupportedModels);
            Assert.HasCount(operation == ModelOperations.Embeddings ? 1 : 0, overridden.SupportedEmbeddingModels);
        }
    }

    [TestMethod]
    [DataRow(6u)]
    [DataRow(12u)]
    [DataRow(9u)]
    public void FractionalAndArrayPooling_AreInvalidDeclarations(uint type)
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
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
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
    public void EmbeddingNameHints_MatchIndependentDelimitedTokens(string source, string hint, bool excluded)
    {
        using GgufTestFiles files = new();
        foreach (int? pooling in new int?[] { null, 0 })
        {
            List<GgufEntry> entries = [Int("llama.embedding_length", 768)];
            if (source == "basename") entries.Add(String("general.basename", hint));
            if (pooling is { } type) entries.Add(Int("llama.pooling_type", type));
            files.Model(source == "filename" ? hint + ".gguf" : "model.gguf",
                name: source == "name" ? hint : "Ordinary Model", additionalMetadata: entries.ToArray());
            using LLamaProvider provider = Create(files);
            Assert.HasCount(excluded ? 0 : 1, provider.SupportedModels);
            Assert.IsEmpty(provider.SupportedEmbeddingModels);
        }
    }

    [TestMethod]
    public void ParentDirectoriesAndBaseModelNames_DoNotSupplyEmbeddingHints()
    {
        using GgufTestFiles files = new();
        files.Model("embedding/embeddings/embed/model.gguf", additionalMetadata:
        [String("general.base_model.0.name", "Embedding"), String("general.base_model.0.basename", "Embed"),
            Int("llama.embedding_length", 768)]);
        using LLamaProvider provider = Create(files);
        Assert.HasCount(1, provider.SupportedModels);
        Assert.IsEmpty(provider.SupportedEmbeddingModels);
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
    public void NameOnlyHints_RequireOperationOverridesEvenWithDimensionOverrides(int? pooling)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("Qwen-Embedding.gguf", architecture: "qwen3", pooling: pooling);
        using LLamaProvider automatic = Create(files, new LLamaModelOptions { EmbeddingDimensions = 256 }, path);
        Assert.IsEmpty(automatic.SupportedModels);
        Assert.IsEmpty(automatic.SupportedEmbeddingModels);
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            using LLamaProvider overridden = Create(files, new LLamaModelOptions { Operations = operation }, path);
            Assert.HasCount(operation == ModelOperations.Chat ? 1 : 0, overridden.SupportedModels);
            Assert.HasCount(operation == ModelOperations.Embeddings ? 1 : 0, overridden.SupportedEmbeddingModels);
            File.WriteAllText(path + ".simulacrum.json", $$"""{"schemaVersion":1,"operations":"{{operation}}"}""");
            using LLamaProvider sidecar = Create(files);
            Assert.HasCount(overridden.SupportedModels.Count, sidecar.SupportedModels);
            Assert.HasCount(overridden.SupportedEmbeddingModels.Count, sidecar.SupportedEmbeddingModels);
        }
    }

    [TestMethod]
    [DataRow(null, null, 256, 256)]
    [DataRow(768, null, null, 768)]
    [DataRow(768, 384, null, 384)]
    [DataRow(768, 384, 256, 256)]
    public void ExplicitEmbeddingDimensions_UseOverrideThenOutputThenHiddenWidth(
        int? hidden, int? output, int? configured, int expected)
    {
        using GgufTestFiles files = new();
        files.Embedding("model.gguf", architecture: "llama", dimensions: hidden, outputDimensions: output, pooling: null);
        using LLamaProvider provider = Create(files, new LLamaModelOptions
        {
            Operations = ModelOperations.Embeddings, EmbeddingDimensions = configured
        });
        IEmbeddingModelInfo model = provider.SupportedEmbeddingModels.Single();
        Assert.AreEqual(expected, model.DefaultDimensions);
        Assert.AreEqual(expected, Options(model).EmbeddingDimensions);
        Assert.IsEmpty(provider.SupportedModels);
    }

    [TestMethod]
    [DataRow("bert")]
    [DataRow("llama")]
    public void RankPooling_PublishesOnlyRerankersAndRejectsChatAndEmbeddingOverrides(string architecture)
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("model.gguf", architecture, pooling: 4);
        using LLamaProvider automatic = Create(files);
        Assert.IsEmpty(automatic.SupportedModels);
        Assert.IsEmpty(automatic.SupportedEmbeddingModels);
        Assert.HasCount(1, automatic.SupportedRerankingModels);
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
                new LLamaModelOptions { Operations = operation, EmbeddingDimensions = 256 }));
            Assert.Contains(path, error.Message);
            Assert.Contains("Rank pooling", error.Message);
        }

        using LLamaProvider excluded = Create(files, new LLamaModelOptions { Operations = ModelOperations.None });
        Assert.IsEmpty(excluded.SupportedModels);
        Assert.IsEmpty(excluded.SupportedEmbeddingModels);
        Assert.IsEmpty(excluded.SupportedRerankingModels);
    }

    [TestMethod]
    public void SidecarAndProgrammaticFields_HaveIndependentPrecedence()
    {
        using GgufTestFiles files = new();
        string path = files.Embedding("nested/model.gguf", architecture: "llama", outputDimensions: 384);
        File.WriteAllText(path + ".simulacrum.json",
            """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":128}""");
        using LLamaProvider inherited = Create(files);
        Assert.AreEqual(128, inherited.SupportedEmbeddingModels.Single().DefaultDimensions);

        using LLamaProvider widthOverride = Create(files, new LLamaModelOptions { EmbeddingDimensions = 256 }, "nested/./model.gguf");
        Assert.AreEqual(ModelOperations.Embeddings, Options(widthOverride.SupportedEmbeddingModels.Single()).Operations);
        Assert.AreEqual(256, widthOverride.SupportedEmbeddingModels.Single().DefaultDimensions);

        using LLamaProvider operationOverride = Create(files, new LLamaModelOptions { Operations = ModelOperations.Chat }, path);
        Assert.IsEmpty(operationOverride.SupportedEmbeddingModels);
        Assert.AreEqual(128, Options(operationOverride.SupportedModels.Single()).EmbeddingDimensions);

        using LLamaProvider both = Create(files, new LLamaModelOptions
        {
            Operations = ModelOperations.Embeddings, EmbeddingDimensions = 512
        }, path);
        Assert.AreEqual(512, both.SupportedEmbeddingModels.Single().DefaultDimensions);
        using LLamaProvider excluded = Create(files, new LLamaModelOptions { Operations = ModelOperations.None }, path);
        Assert.IsEmpty(excluded.SupportedModels);
        Assert.IsEmpty(excluded.SupportedEmbeddingModels);
    }

    [TestMethod]
    [DataRow("None", 0, 0)]
    [DataRow("Chat", 1, 0)]
    [DataRow("Embeddings", 0, 1)]
    [DataRow("Reranking", 0, 0)]
    public void SidecarOperations_AcceptSupportedStringNames(string operation, int chats, int embeddings)
    {
        using GgufTestFiles files = new();
        string path = files.Model();
        File.WriteAllText(path + ".simulacrum.json",
            $$"""{"schemaVersion":1,"operations":"{{operation}}","embeddingDimensions":256}""");
        using LLamaProvider provider = Create(files);
        Assert.HasCount(chats, provider.SupportedModels);
        Assert.HasCount(embeddings, provider.SupportedEmbeddingModels);
        Assert.HasCount(operation == "Reranking" ? 1 : 0, provider.SupportedRerankingModels);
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
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            new LLamaModelOptions { Operations = (ModelOperations)operation }));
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
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            new LLamaModelOptions { Operations = operation, EmbeddingDimensions = dimensions }));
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
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files));
        Assert.Contains(path, error.Message);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void ExplicitOperations_RequirePositiveContextLength(int contextLength)
    {
        using GgufTestFiles files = new();
        string path = files.Model(contextLength: contextLength);
        foreach (ModelOperations operation in new[] { ModelOperations.Chat, ModelOperations.Embeddings })
        {
            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
                new LLamaModelOptions { Operations = operation, EmbeddingDimensions = 256 }));
            Assert.Contains(path, error.Message);
            Assert.Contains("context length", error.Message);
        }

        using LLamaProvider excluded = Create(files, new LLamaModelOptions { Operations = ModelOperations.None });
        Assert.IsEmpty(excluded.SupportedModels);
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
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            new LLamaModelOptions { Operations = ModelOperations.None }, target));
        Assert.Contains(Path.Combine(files.DirectoryPath, target), error.Message);
        Assert.Contains("readable, non-projector", error.Message);
    }

    [TestMethod]
    public void MissingArchitecture_CannotBeRepairedByDimensionConfiguration()
    {
        using GgufTestFiles files = new();
        string path = files.Write("model.gguf", Int("llama.context_length", 512));
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            new LLamaModelOptions { Operations = ModelOperations.Embeddings, EmbeddingDimensions = 256 }));
        Assert.Contains(path, error.Message);
        Assert.Contains("architecture", error.Message);
    }

    [TestMethod]
    public void OverrideInAnEmptyDirectory_IdentifiesTheMissingPath()
    {
        using GgufTestFiles files = new();
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files,
            new LLamaModelOptions { Operations = ModelOperations.Embeddings }, "missing.gguf"));
        Assert.Contains(Path.Combine(files.DirectoryPath, "missing.gguf"), error.Message);
    }

    [TestMethod]
    public void ProjectorSidecar_CannotOverrideOperationClassification()
    {
        using GgufTestFiles files = new();
        files.Model();
        string path = files.Projector();
        File.WriteAllText(path + ".simulacrum.json", """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":256}""");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files));
        Assert.Contains(path, error.Message);
        Assert.Contains("non-projector", error.Message);
    }

    [TestMethod]
    public void Classification_PrecedesChatSettingsAndCountsOnlyEligibleChatModelsForPairing()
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

        using LLamaProvider provider = Create(files);
        Assert.AreEqual(projector, Options(provider.SupportedModels.Single()).ProjectorPath);
        Assert.HasCount(2, provider.SupportedEmbeddingModels);
        IEmbeddingModelInfo model = provider.SupportedEmbeddingModels.Single(model => (string)model.Properties!["path"] == embedding);
        Assert.AreEqual("unimplemented", Options(model).ToolProfile);
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.IsTrue(Options(model).EnableVision);
        Assert.AreEqual(ModelOperations.Embeddings, model.Operations);
        Assert.IsNull(Options(provider.SupportedEmbeddingModels.Single(model => (string)model.Properties!["path"] == secondEmbedding)).ProjectorPath);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UniqueEmbeddingPair_ReportsDeclaredModalitiesEvenWhenVisionIsDisabled(bool disabled)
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

        using LLamaProvider provider = Create(files);
        IEmbeddingModelInfo model = provider.SupportedEmbeddingModels.Single();
        Assert.IsEmpty(provider.SupportedModels);
        Assert.AreEqual(projector, Options(model).ProjectorPath);
        Assert.AreEqual(2048, model.DefaultDimensions);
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
    public void AmbiguousEmbeddingPair_RequiresExplicitProjector(string additionalFile)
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

        using LLamaProvider provider = Create(files);
        IEmbeddingModelInfo model = provider.SupportedEmbeddingModels.Single(model => (string)model.Properties!["path"] == embedding);
        Assert.IsNull(Options(model).ProjectorPath);
        File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"enableVision":true}""");
        InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => Create(files));
        Assert.Contains(embedding, error.Message);
        Assert.Contains("enableVision=true", error.Message);
    }

    [TestMethod]
    public void DuplicateFilenameIds_RetainDistinctPathsAndDisplayConventions()
    {
        using GgufTestFiles files = new();
        string one = files.Embedding("one/same.gguf");
        string two = files.Model("two/same.gguf", name: null, fileType: null, template: null,
            architecture: "nomic-bert", additionalMetadata:
            [Int("nomic-bert.embedding_length", 1024), Int("nomic-bert.pooling_type", 2),
                String("general.base_model.0.organization", "Embedding Publisher")]);
        using LLamaProvider provider = Create(files);
        Assert.IsEmpty(provider.SupportedModels);
        Assert.HasCount(2, provider.SupportedEmbeddingModels);
        IEmbeddingModelInfo first = provider.SupportedEmbeddingModels.Single(m => (string)m.Properties!["path"] == one);
        IEmbeddingModelInfo second = provider.SupportedEmbeddingModels.Single(m => (string)m.Properties!["path"] == two);
        Assert.AreEqual("same", first.Id);
        Assert.AreEqual("same", second.Id);
        Assert.AreEqual("same : GUESSED", second.Name);
        Assert.AreEqual("Embedding Publisher", second.Publisher);
        Assert.AreEqual(1024, second.DefaultDimensions);
    }

    [TestMethod]
    public async Task FailedConfigurationRefresh_PreservesBothCatalogsAndCache()
    {
        using GgufTestFiles files = new();
        files.Model();
        string embedding = files.Embedding();
        using LLamaProvider provider = Create(files);
        IReadOnlyList<IModelInfo> chats = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        string cached = File.ReadAllText(cachePath);
        File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":0}""");
        InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => provider.RefreshModelsAsync(CancellationToken.None));
        Assert.Contains(embedding, error.Message);
        Assert.AreSame(chats, provider.SupportedModels);
        Assert.AreSame(embeddings, provider.SupportedEmbeddingModels);
        Assert.AreEqual(cached, File.ReadAllText(cachePath));
    }

    [TestMethod]
    public async Task SidecarOperationRefresh_ReplacesBothCatalogsAndRetainsPreviousCollections()
    {
        using GgufTestFiles files = new();
        string chat = files.Model();
        string embedding = files.Embedding();
        using LLamaProvider provider = Create(files);
        IReadOnlyList<IModelInfo> chats = provider.SupportedModels;
        IReadOnlyList<IEmbeddingModelInfo> embeddings = provider.SupportedEmbeddingModels;
        File.WriteAllText(embedding + ".simulacrum.json", """{"schemaVersion":1,"operations":"None"}""");
        File.WriteAllText(chat + ".simulacrum.json", """{"schemaVersion":1,"operations":"Embeddings","embeddingDimensions":256}""");
        await provider.RefreshModelsAsync(CancellationToken.None);
        Assert.IsEmpty(provider.SupportedModels);
        IEmbeddingModelInfo current = provider.SupportedEmbeddingModels.Single();
        Assert.AreEqual(chat, current.Properties!["path"]);
        Assert.AreEqual(256, current.DefaultDimensions);
        Assert.HasCount(1, chats);
        Assert.HasCount(1, embeddings);
        Assert.AreEqual(embedding, embeddings[0].Properties!["path"]);
        Assert.AreEqual(768, embeddings[0].DefaultDimensions);
    }

    [TestMethod]
    public void PublishedClassification_SurvivesProviderRecreation()
    {
        using GgufTestFiles files = new();
        files.Model();
        files.Embedding();
        using LLamaProvider first = Create(files);
        using LLamaProvider second = Create(files);
        Assert.AreEqual(first.SupportedModels.Single().Id, second.SupportedModels.Single().Id);
        IEmbeddingModelInfo restored = second.SupportedEmbeddingModels.Single();
        Assert.AreEqual(first.SupportedEmbeddingModels.Single().DefaultDimensions, restored.DefaultDimensions);
        Assert.AreEqual(ModelOperations.Embeddings, Options(restored).Operations);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IDictionary<string, object>)restored.Properties!).Clear());
    }

    [TestMethod]
    public void SnapshotsWithoutOperationClassification_CannotRestoreEncodersAsChat()
    {
        using GgufTestFiles files = new();
        files.Embedding();
        using (LLamaProvider provider = Create(files))
        {
            Assert.HasCount(1, provider.SupportedEmbeddingModels);
        }

        string cachePath = Directory.GetFiles(files.CacheDirectory, "*.models.json").Single();
        JsonNode envelope = JsonNode.Parse(File.ReadAllText(cachePath))!;
        JsonObject options = envelope["payload"]!["models"]![0]!["configuration"]!["options"]!.AsObject();
        options.Remove("operations");
        options.Remove("embeddingDimensions");
        File.WriteAllText(cachePath, envelope.ToJsonString());
        using LLamaProvider restored = Create(files);
        Assert.IsEmpty(restored.SupportedModels);
        Assert.AreEqual(768, restored.SupportedEmbeddingModels.Single().DefaultDimensions);
    }

    private static LLamaModelOptions Options(IModelInfo model) => (LLamaModelOptions)model.Properties!["llama.options"];

    private static LLamaProvider Create(GgufTestFiles files, LLamaModelOptions? modelOptions = null, string target = "model.gguf") =>
        new(new LLamaProviderOptions
        {
            ModelsDirectoryPath = files.DirectoryPath,
            ModelOverrides = modelOptions is null ? new Dictionary<string, LLamaModelOptions>() :
                new Dictionary<string, LLamaModelOptions> { [target] = modelOptions }
        }, (_, _, _) => throw new AssertFailedException("Metadata discovery must not create a native chat client."), files.CacheDirectory);
}
