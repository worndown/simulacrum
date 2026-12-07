namespace Simulacrum.AI.Core.Utilities;

/// <summary>
/// Immutable chat and embedding collections published as one catalog state.
/// </summary>
internal sealed record ModelCatalogSnapshot(
    IReadOnlyList<IModelInfo> Models,
    IReadOnlyList<IEmbeddingModelInfo> EmbeddingModels)
{
    internal static ModelCatalogSnapshot Empty { get; } = new(
        Array.Empty<IModelInfo>(), Array.Empty<IEmbeddingModelInfo>());

    /// <summary>
    /// Copies and partitions discovery descriptors by their supported operations.
    /// </summary>
    internal static ModelCatalogSnapshot Create(IEnumerable<IModelInfo> descriptors)
    {
        List<IModelInfo> models = [];
        List<IEmbeddingModelInfo> embeddingModels = [];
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
        }

        return new ModelCatalogSnapshot(models.AsReadOnly(), embeddingModels.AsReadOnly());
    }

    /// <summary>
    /// Replaces chat entries while retaining the published embedding collection.
    /// </summary>
    internal ModelCatalogSnapshot WithModels(IEnumerable<IModelInfo> models)
        => new(Array.AsReadOnly(models.ToArray()), this.EmbeddingModels);
}
