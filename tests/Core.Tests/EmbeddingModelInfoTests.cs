namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingModelInfoTests
{
    [TestMethod]
    public void Constructor_ExposesEmbeddingMetadataThroughConcreteAndInterfaceTypes()
    {
        EmbeddingModelInfo model = new("OpenAI", "text-embedding-3-small", "Embedding model", 8192, 1536);
        IEmbeddingModelInfo embedding = model;
        IModelInfo general = embedding;

        Assert.AreEqual("OpenAI", model.Publisher);
        Assert.AreEqual("text-embedding-3-small", model.Id);
        Assert.AreEqual("Embedding model", model.Name);
        Assert.AreEqual(model.Name, model.ToString());
        Assert.AreEqual(8192, general.ContextLength);
        Assert.AreEqual(1536, embedding.DefaultDimensions);
        Assert.IsFalse(embedding.SupportsDimensionReduction);
        Assert.AreEqual(ModelOperations.Embeddings, model.Operations);
        Assert.AreEqual(ModelOperations.Embeddings, embedding.Operations);
        Assert.AreEqual(ModelOperations.Embeddings, general.Operations);
        Assert.AreEqual(0, general.MaxTokens);
        Assert.AreEqual(Features.None, general.Features);
        Assert.AreEqual(Modalities.Text, general.InputModality);
        Assert.AreEqual(Modalities.Vector, general.OutputModality);
        Assert.AreSame(ReasoningCapabilities.None, general.Reasoning);
        Assert.IsNull(general.Properties);
    }

    [TestMethod]
    public void ExternalImplementation_DefaultsToEmbeddingsThroughBothInterfaces()
    {
        // This source implementation supplies no Operations member.
        IEmbeddingModelInfo embedding = new ExternalEmbeddingModelInfo("External", "embedding");
        IModelInfo general = embedding;

        Assert.AreEqual(ModelOperations.Embeddings, embedding.Operations);
        Assert.AreEqual(ModelOperations.Embeddings, general.Operations);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void Constructor_RejectsBlankPublisher(string? publisher)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new EmbeddingModelInfo(publisher!, "embedding", "Model", 1, 1));
        Assert.AreEqual("publisher", exception.ParamName);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow(" \t\r\n")]
    public void Constructor_RejectsBlankId(string? id)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new EmbeddingModelInfo("Publisher", id!, "Model", 1, 1));
        Assert.AreEqual("id", exception.ParamName);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void Constructor_RejectsNonpositiveContextLength(int contextLength)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new EmbeddingModelInfo("Publisher", "embedding", "Model", contextLength, 1));
        Assert.AreEqual("contextLength", exception.ParamName);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    public void Constructor_RejectsNonpositiveDimensions(int dimensions)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => new EmbeddingModelInfo("Publisher", "embedding", "Model", 1, dimensions));
        Assert.AreEqual("defaultDimensions", exception.ParamName);
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(int.MaxValue, int.MaxValue)]
    public void Constructor_AcceptsPositiveLimitsAndDimensionReduction(int contextLength, int dimensions)
    {
        EmbeddingModelInfo model = new("Publisher", "embedding", "Model", contextLength, dimensions, true);

        Assert.AreEqual(contextLength, model.ContextLength);
        Assert.AreEqual(dimensions, model.DefaultDimensions);
        Assert.IsTrue(model.SupportsDimensionReduction);
    }

    [TestMethod]
    public void Constructor_TrimsPublisherAndPreservesExactRequestId()
    {
        EmbeddingModelInfo model = new("  OpenAI \t", " models/Embedding-ID ", "Display name", 1, 1);

        Assert.AreEqual("OpenAI", model.Publisher);
        Assert.AreEqual(" models/Embedding-ID ", model.Id);
    }

    [TestMethod]
    public void Properties_AreCopiedAndCannotBeMutatedThroughDictionaryInterface()
    {
        Dictionary<string, object> properties = new() { ["architecture"] = "bert", ["dimensions"] = 768 };
        EmbeddingModelInfo model = new("Publisher", "embedding", "Model", 512, 768, properties: properties);
        properties["architecture"] = "changed";
        properties.Remove("dimensions");
        properties["added"] = true;

        Assert.IsNotNull(model.Properties);
        Assert.AreNotSame(properties, model.Properties);
        Assert.HasCount(2, model.Properties);
        Assert.AreEqual("bert", model.Properties["architecture"]);
        Assert.AreEqual(768, model.Properties["dimensions"]);
        IDictionary<string, object> dictionary = (IDictionary<string, object>)model.Properties;
        Assert.IsTrue(dictionary.IsReadOnly);
        Assert.ThrowsExactly<NotSupportedException>(() => dictionary["architecture"] = "mutated");
        Assert.ThrowsExactly<NotSupportedException>(() => dictionary.Clear());
    }

    [TestMethod]
    public void Identity_IgnoresOperationsDimensionsAndDisplayMetadataAcrossImplementations()
    {
        EmbeddingModelInfo model = new("OpenAI", "model", "Embedding", 8192, 1536);
        EmbeddingModelInfo differentMetadata = new("OPENAI", "model", "Other", 2048, 3072, true,
            new Dictionary<string, object> { ["version"] = 2 });
        ModelInfo chat = new("openai", "model", "Chat", 1024, 4096, Features.Functions,
            Modalities.Image, Modalities.Text);
        IEmbeddingModelInfo external = new ExternalEmbeddingModelInfo("oPeNaI", "model");

        foreach (IModelInfo other in new IModelInfo[] { differentMetadata, chat, external })
        {
            Assert.IsTrue(model.Equals(other));
            Assert.IsTrue(other.Equals(model));
            Assert.IsTrue(model.Equals((object)other));
            Assert.IsTrue(other.Equals((object)model));
            Assert.AreEqual(model.GetHashCode(), other.GetHashCode());
            Assert.IsTrue(ModelInfoEqualityComparer.Instance.Equals(model, other));
        }

        Assert.IsTrue(model == differentMetadata);
        Assert.IsFalse(model != differentMetadata);
        HashSet<IModelInfo> models = new(ModelInfoEqualityComparer.Instance) { model, differentMetadata, chat, external };
        Assert.HasCount(1, models);
    }

    [TestMethod]
    [DataRow("Other", "model")]
    [DataRow("OpenAI", "MODEL")]
    [DataRow("OpenAI", "model ")]
    public void Identity_UsesCaseInsensitivePublisherAndOrdinalId(string publisher, string id)
    {
        EmbeddingModelInfo model = new("OpenAI", "model", "Embedding", 1, 1);
        EmbeddingModelInfo other = new(publisher, id, "Embedding", 1, 1);
        IEmbeddingModelInfo external = new ExternalEmbeddingModelInfo(publisher, id);

        Assert.IsFalse(model.Equals(other));
        Assert.IsFalse(model.Equals(external));
        Assert.IsFalse(external.Equals(model));
        Assert.IsFalse(model == other);
        Assert.IsTrue(model != other);
    }

    [TestMethod]
    public void Identity_HandlesNullUnrelatedObjectsAndSameReference()
    {
        EmbeddingModelInfo model = new("Publisher", "embedding", "Model", 1, 1);
        EmbeddingModelInfo? absent = null;

        Assert.IsTrue(model.Equals(model));
        Assert.IsTrue(model.Equals((IModelInfo)model));
        Assert.IsTrue(model.Equals((object)model));
        Assert.IsFalse(model.Equals(absent));
        Assert.IsFalse(model.Equals((IModelInfo?)null));
        Assert.IsFalse(model.Equals((object?)null));
        Assert.IsFalse(model.Equals("embedding"));
        Assert.IsFalse(model == absent);
        Assert.IsFalse(absent == model);
        Assert.IsTrue(model != absent);
        Assert.IsTrue(absent == null);
        Assert.IsFalse(absent != null);
    }

    private sealed class ExternalEmbeddingModelInfo(string publisher, string id) : IEmbeddingModelInfo
    {
        public string Publisher => publisher;
        public string Id => id;
        public string Name => "External embedding";
        public int MaxTokens => 0;
        public int ContextLength => 512;
        public int DefaultDimensions => 768;
        public bool SupportsDimensionReduction => false;
        public Features Features => Features.None;
        public Modalities InputModality => Modalities.Text;
        public Modalities OutputModality => Modalities.Vector;
        public IReadOnlyDictionary<string, object>? Properties => null;
        public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;
        public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);
        public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);
        public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);
    }
}
