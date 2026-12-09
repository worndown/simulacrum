namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingModelInfoTests
{
    [TestMethod]
    public void Constructor_ExposesRerankingMetadataThroughConcreteAndInterfaceTypes()
    {
        RerankingModelInfo model = new("Qwen", "reranker", "Reranking model", 40960);
        IRerankingModelInfo reranking = model;
        IModelInfo general = reranking;

        Assert.AreEqual("Qwen", model.Publisher);
        Assert.AreEqual("reranker", model.Id);
        Assert.AreEqual("Reranking model", model.Name);
        Assert.AreEqual(model.Name, model.ToString());
        Assert.AreEqual(40960, general.ContextLength);
        Assert.AreEqual(ModelOperations.Reranking, model.Operations);
        Assert.AreEqual(ModelOperations.Reranking, reranking.Operations);
        Assert.AreEqual(ModelOperations.Reranking, general.Operations);
        Assert.AreEqual(0, general.MaxTokens);
        Assert.AreEqual(Features.None, general.Features);
        Assert.AreEqual(Modalities.Text, general.InputModality);
        Assert.AreEqual(Modalities.Scalar, general.OutputModality);
        Assert.AreSame(ReasoningCapabilities.None, general.Reasoning);
        Assert.IsNull(general.Properties);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void Constructor_RejectsBlankPublisher(string? publisher)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new RerankingModelInfo(publisher!, "reranker", "Model", 1));
        Assert.AreEqual("publisher", exception.ParamName);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void Constructor_RejectsBlankId(string? id)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new RerankingModelInfo("Publisher", id!, "Model", 1));
        Assert.AreEqual("id", exception.ParamName);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void Constructor_RejectsNonpositiveContextLength(int contextLength)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new RerankingModelInfo("Publisher", "reranker", "Model", contextLength));
        Assert.AreEqual("contextLength", exception.ParamName);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(int.MaxValue)]
    public void Constructor_AcceptsPositiveContextLength(int contextLength)
    {
        RerankingModelInfo model = new("Publisher", "reranker", "Model", contextLength);
        Assert.AreEqual(contextLength, model.ContextLength);
    }

    [TestMethod]
    public void Constructor_TrimsPublisherAndPreservesExactRequestId()
    {
        RerankingModelInfo model = new("  Qwen \t", " models/Reranker-ID ", "Display name", 1);
        Assert.AreEqual("Qwen", model.Publisher);
        Assert.AreEqual(" models/Reranker-ID ", model.Id);
    }

    [TestMethod]
    public void Properties_CopyLocalMetadataIntoReadOnlyDictionary()
    {
        string[] labels = ["no", "yes"];
        Dictionary<string, object> properties = new()
        {
            ["path"] = "model.gguf", ["arch"] = "qwen3", ["llama.options"] = new LLamaModelOptions(),
            ["qwen3.pooling_type"] = 4, ["qwen3.attention.causal"] = true, ["qwen3.embedding_length"] = 1024,
            ["tokenizer.chat_template.rerank"] = "{query} {document}",
            ["classifier.labels"] = labels, ["llama.reranking_detection"] = "rank-pooling"
        };
        Dictionary<string, object> expected = new(properties);
        RerankingModelInfo model = new("Publisher", "reranker", "Model", 512, properties);
        properties["path"] = "changed";
        properties.Remove("arch");
        properties["added"] = true;

        Assert.IsNotNull(model.Properties);
        Assert.AreNotSame(properties, model.Properties);
        Assert.HasCount(expected.Count, model.Properties);
        foreach ((string key, object value) in expected)
        {
            Assert.AreEqual(value, model.Properties[key]);
        }

        // Property values retain their references, following EmbeddingModelInfo's shallow copy.
        Assert.AreSame(labels, model.Properties["classifier.labels"]);
        IDictionary<string, object> dictionary = (IDictionary<string, object>)model.Properties;
        Assert.IsTrue(dictionary.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => dictionary["path"] = "mutated");
        Assert.ThrowsExactly<NotSupportedException>(() => dictionary.Clear());
    }

    [TestMethod]
    public void Identity_IgnoresOperationsContextDisplayNameAndLocalPath()
    {
        RerankingModelInfo model = new("Publisher", "reranking", "Reranker", 512,
            new Dictionary<string, object> { ["path"] = "first/model.gguf" });
        RerankingModelInfo differentMetadata = new("PUBLISHER", "reranking", "Other", 2048,
            new Dictionary<string, object> { ["path"] = "second/model.gguf" });
        ModelInfo chat = new("publisher", "reranking", "Chat", 1024, 4096, Features.Functions,
            Modalities.Image, Modalities.Text);
        EmbeddingModelInfo embedding = new("publisher", "reranking", "Embedding", 8192, 768);
        IRerankingModelInfo external = new ExternalRerankingModelInfo();

        foreach (IModelInfo other in new IModelInfo[] { differentMetadata, chat, embedding, external })
        {
            Assert.IsTrue(model.Equals(other));
            Assert.IsTrue(other.Equals(model));
            Assert.IsTrue(model.Equals((object)other));
            Assert.IsTrue(other.Equals((object)model));
            Assert.AreEqual(model.GetHashCode(), other.GetHashCode());
        }

        Assert.IsTrue(model == differentMetadata);
        Assert.IsFalse(model != differentMetadata);
        HashSet<IModelInfo> models = new(ModelInfoEqualityComparer.Instance) { model, differentMetadata, chat, embedding, external };
        Assert.HasCount(1, models);
    }

    [TestMethod]
    [DataRow("Other", "reranking")]
    [DataRow("Publisher", "RERANKING")]
    [DataRow("Publisher", "reranking ")]
    public void Identity_UsesCaseInsensitivePublisherAndOrdinalId(string publisher, string id)
    {
        RerankingModelInfo model = new("Publisher", "reranking", "Model", 1);
        RerankingModelInfo other = new(publisher, id, "Model", 1);
        Assert.IsFalse(model.Equals(other));
        Assert.IsFalse(model.Equals((IModelInfo)other));
        Assert.IsFalse(model == other);
        Assert.IsTrue(model != other);
    }

    [TestMethod]
    public void Identity_HandlesNullUnrelatedObjectsAndSameReference()
    {
        RerankingModelInfo model = new("Publisher", "reranking", "Model", 1);
        RerankingModelInfo? absent = null;
        Assert.IsTrue(model.Equals(model));
        Assert.IsTrue(model.Equals((IModelInfo)model));
        Assert.IsTrue(model.Equals((object)model));
        Assert.IsFalse(model.Equals(absent));
        Assert.IsFalse(model.Equals((IModelInfo?)null));
        Assert.IsFalse(model.Equals((object?)null));
        Assert.IsFalse(model.Equals("reranking"));
        Assert.IsFalse(model == absent);
        Assert.IsFalse(absent == model);
        Assert.IsTrue(model != absent);
        Assert.IsTrue(absent == null);
        Assert.IsFalse(absent != null);
    }

    [TestMethod]
    public void ExternalImplementation_DefaultsToRerankingThroughBothInterfaces()
    {
        // This source implementation supplies no Operations member.
        IRerankingModelInfo reranking = new ExternalRerankingModelInfo();
        IModelInfo general = reranking;

        Assert.AreEqual(ModelOperations.Reranking, reranking.Operations);
        Assert.AreEqual(ModelOperations.Reranking, general.Operations);
    }

    [TestMethod]
    public void DefaultRerankingOperation_PreservesLegacyChatAndEmbeddingDefaults()
    {
        IModelInfo chat = new LegacyModelInfo();
        IRerankingModelInfo reranking = new ExternalRerankingModelInfo();
        IEmbeddingModelInfo embedding = new EmbeddingModelInfo("Publisher", "embedding", "Embedding", 512, 768);

        Assert.AreEqual(ModelOperations.Chat, chat.Operations);
        Assert.AreEqual(ModelOperations.Reranking, ((IModelInfo)reranking).Operations);
        Assert.AreEqual(ModelOperations.Embeddings, ((IModelInfo)embedding).Operations);
    }

    internal sealed class ExternalRerankingModelInfo : IRerankingModelInfo
    {
        public string Publisher => "Publisher";
        public string Id => "reranking";
        public string Name => "External reranker";
        public int MaxTokens => 0;
        public int ContextLength => 512;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Scalar;
        public IReadOnlyDictionary<string, object>? Properties => null;
        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;
        public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
        public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);
        public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);
    }

    private sealed class LegacyModelInfo : IModelInfo
    {
        public string Publisher => "Publisher";
        public string Id => "chat";
        public string Name => "Legacy chat model";
        public int MaxTokens => 1;
        public int ContextLength => 512;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Text;
        public IReadOnlyDictionary<string, object>? Properties => null;
        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;
        public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
        public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);
        public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);
    }
}
