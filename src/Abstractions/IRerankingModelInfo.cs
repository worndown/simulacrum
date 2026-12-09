namespace Simulacrum.AI;

/// <summary>
/// Describes a text reranking model that returns scalar relevance scores for candidate texts.
/// </summary>
public interface IRerankingModelInfo : IModelInfo
{
    /// <summary>
    /// Reranking implementations default to the reranking operation, including through <see cref="IModelInfo"/>.
    /// </summary>
    ModelOperations IModelInfo.Operations => ModelOperations.Reranking;
}
