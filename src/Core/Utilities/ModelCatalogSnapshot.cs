namespace Simulacrum.AI.Core.Utilities;

/// <summary>
/// Validates and copies discovery descriptors into one immutable snapshot.
/// </summary>
internal static class ModelCatalogSnapshot
{
    internal static IReadOnlyList<IModelInfo> Create(IEnumerable<IModelInfo> descriptors)
    {
        List<IModelInfo> models = [];
        foreach (IModelInfo model in descriptors)
        {
            if ((model.Operations & ModelOperations.Embeddings) != 0 && model is not IEmbeddingModelInfo)
            {
                throw new ArgumentException("Embedding descriptors must implement IEmbeddingModelInfo.", nameof(descriptors));
            }

            if ((model.Operations & ModelOperations.Reranking) != 0 && model is not IRerankingModelInfo)
            {
                throw new ArgumentException("Reranking descriptors must implement IRerankingModelInfo.", nameof(descriptors));
            }

            models.Add(model);
        }

        return models.AsReadOnly();
    }
}
