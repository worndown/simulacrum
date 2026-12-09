namespace Simulacrum.AI.Core.Utilities;

/// <summary>
/// Immutable chat, embedding, and reranking collections published as one catalog state.
/// </summary>
internal sealed record ModelCatalogSnapshot(
    IReadOnlyList<IModelInfo> Models,
    IReadOnlyList<IEmbeddingModelInfo> EmbeddingModels,
    IReadOnlyList<IRerankingModelInfo> RerankingModels)
{
    internal static ModelCatalogSnapshot Empty { get; } = new(
        Array.Empty<IModelInfo>(), Array.Empty<IEmbeddingModelInfo>(), Array.Empty<IRerankingModelInfo>());

    /// <summary>
    /// Copies and partitions discovery descriptors by their supported operations.
    /// </summary>
    internal static ModelCatalogSnapshot Create(IEnumerable<IModelInfo> descriptors)
    {
        List<IModelInfo> models = [];
        List<IEmbeddingModelInfo> embeddingModels = [];
        List<IRerankingModelInfo> rerankingModels = [];
        foreach (IModelInfo model in descriptors)
        {
            ModelOperations operations = model.Operations;
            if ((operations & ModelOperations.Chat) != 0)
            {
                models.Add(model);
            }

            if ((operations & ModelOperations.Embeddings) != 0)
            {
                if (model is not IEmbeddingModelInfo embeddingModel)
                {
                    throw new ArgumentException("Embedding descriptors must implement IEmbeddingModelInfo.", nameof(descriptors));
                }

                embeddingModels.Add(embeddingModel);
            }

            if ((operations & ModelOperations.Reranking) != 0)
            {
                if (model is not IRerankingModelInfo rerankingModel)
                {
                    throw new ArgumentException("Reranking descriptors must implement IRerankingModelInfo.", nameof(descriptors));
                }

                rerankingModels.Add(rerankingModel);
            }
        }

        return new ModelCatalogSnapshot(models.AsReadOnly(), embeddingModels.AsReadOnly(), rerankingModels.AsReadOnly());
    }

    /// <summary>
    /// Replaces chat entries while retaining the published embedding and reranking collections.
    /// </summary>
    internal ModelCatalogSnapshot WithModels(IEnumerable<IModelInfo> models)
        => new(Array.AsReadOnly(models.ToArray()), this.EmbeddingModels, this.RerankingModels);
}
