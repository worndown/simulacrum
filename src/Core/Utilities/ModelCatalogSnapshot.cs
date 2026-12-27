namespace Simulacrum.AI.Core.Utilities;

/// <summary>
/// Validates and copies discovery descriptors into one immutable snapshot.
/// </summary>
internal static class ModelCatalogSnapshot
{
    internal static IReadOnlyList<ModelInfo> Create(IEnumerable<ModelInfo> descriptors)
    {
        List<ModelInfo> models = [];
        foreach (ModelInfo model in descriptors)
        {
            ArgumentNullException.ThrowIfNull(model);
            models.Add(model);
        }

        return models.AsReadOnly();
    }
}
