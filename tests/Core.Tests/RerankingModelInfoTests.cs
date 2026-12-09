namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingModelInfoTests
{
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
