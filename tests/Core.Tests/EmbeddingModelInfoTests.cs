namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class EmbeddingModelInfoTests
{
    [TestMethod]
    public void EmbeddingDetails_AllowUnknownWidthAndIndependentCapabilities()
    {
        ModelInfo model = new("embedding") { Capabilities = new() { Embeddings = true } };
        Assert.IsNull(model.Embedding);
        ModelInfo configured = model with { Embedding = new() { DefaultDimensions = 1536, SupportsDimensionReduction = true } };
        Assert.AreEqual(1536, configured.Embedding!.DefaultDimensions);
        Assert.IsTrue(configured.Embedding.SupportsDimensionReduction == true);
        Assert.IsNull(model.Embedding);
        Assert.IsNull(configured.MaxOutputTokens);
        Assert.IsNull(configured.Supports(ModelOperations.Chat));
    }
}
