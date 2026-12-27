namespace Simulacrum.AI.Core.Tests;

[TestClass]
[TestCategory("Unit")]
public sealed class CloudEmbeddingRegistryTests
{
    [TestMethod]
    [DataRow(ModelPublishers.OpenAI, "text-embedding-3-small", 1536, 8192, true)]
    [DataRow(ModelPublishers.OpenAI, "text-embedding-3-large", 3072, 8192, true)]
    [DataRow(ModelPublishers.OpenAI, "text-embedding-ada-002", 1536, 8192, false)]
    [DataRow(ModelPublishers.Google, "gemini-embedding-001", 3072, 2048, true)]
    public void Definitions_ProvideKnownTextEmbeddingMetadata(
        string publisher, string id, int dimensions, int contextLength, bool supportsDimensionReduction)
    {
        IReadOnlyList<ModelInfo> models = publisher == ModelPublishers.OpenAI
            ? ModelRegistry.OpenAI.AllEmbeddingModels
            : ModelRegistry.Google.AllEmbeddingModels;
        ModelInfo model = models.Single(model => model.Id == id);

        Assert.AreEqual(publisher, model.Publisher);
        Assert.AreEqual(dimensions, model.Embedding?.DefaultDimensions);
        Assert.AreEqual(contextLength, model.ContextLength);
        Assert.AreEqual(supportsDimensionReduction, model.Embedding?.SupportsDimensionReduction);
        Assert.IsTrue(model.Supports(ModelOperations.Embeddings) == true);
        Assert.IsNull(model.MaxOutputTokens);
        Assert.IsTrue(model.Capabilities.Functions == false);
        Assert.AreEqual(Modalities.Text, model.InputModality);
        Assert.AreEqual(Modalities.Vector, model.OutputModality);
        Assert.AreSame(ReasoningCapabilities.None, model.Reasoning);
        Assert.IsFalse(string.IsNullOrWhiteSpace(model.Name));
    }

    [TestMethod]
    public void Registries_KeepChatAndEmbeddingDefinitionsSeparate()
    {
        Assert.HasCount(3, ModelRegistry.OpenAI.AllEmbeddingModels);
        Assert.HasCount(1, ModelRegistry.Google.AllEmbeddingModels);
        ModelInfo[] chat = [.. ModelRegistry.OpenAI.AllModels, .. ModelRegistry.Google.AllModels];
        ModelInfo[] embeddings = [.. ModelRegistry.OpenAI.AllEmbeddingModels, .. ModelRegistry.Google.AllEmbeddingModels];
        Assert.IsTrue(chat.All(model => model.Supports(ModelOperations.Chat) == true));
        Assert.IsTrue(embeddings.All(model => !chat.Contains(model)));
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbeddingAda002, embeddings[0]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Small, embeddings[1]);
        Assert.AreSame(ModelRegistry.OpenAI.TextEmbedding3Large, embeddings[2]);
        Assert.AreSame(ModelRegistry.Google.GeminiEmbedding001, embeddings[3]);
    }
}
