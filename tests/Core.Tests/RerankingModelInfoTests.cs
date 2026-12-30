namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class RerankingModelInfoTests
{
    internal static ModelInfo Model => new("reranking") { Publisher = "Publisher", Capabilities = new() { Reranking = true }, ContextLength = 40960, InputModality = Modalities.Text, OutputModality = Modalities.Scalar };

    [TestMethod]
    public void RerankingDetails_AllowUnknownScoreKindAndIndependentCapabilities()
    {
        ModelInfo model = Model;
        Assert.IsTrue(model.Supports(ModelOperations.Reranking) == true);
        Assert.IsNull(model.MaxOutputTokens);
        Assert.IsNull(model.Reranking);
        ModelInfo configured = model with { Reranking = new() { ScoreKind = RerankScoreKind.Probability } };
        Assert.AreEqual(RerankScoreKind.Probability, configured.Reranking!.ScoreKind);
        Assert.IsNull(model.Reranking);
        Assert.IsNull(configured.Supports(ModelOperations.Chat));
    }
}
