namespace Simulacrum.AI;

/// <summary>
/// Operations supported by a model.
/// </summary>
[Flags]
public enum ModelOperations
{
    /// <summary>
    /// No supported operations.
    /// </summary>
    None = 0,

    /// <summary>
    /// Generates chat responses.
    /// </summary>
    Chat = 1,

    /// <summary>
    /// Generates embedding vectors.
    /// </summary>
    Embeddings = 2,

    /// <summary>
    /// Ranks candidate texts by relevance to a query through <see cref="IReranker"/>.
    /// </summary>
    Reranking = 4
}
