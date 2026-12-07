using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Describes a model that generates one embedding vector per input string.
/// </summary>
public interface IEmbeddingModelInfo : IModelInfo
{
    /// <summary>
    /// Gets the default number of components in an embedding vector.
    /// </summary>
    int DefaultDimensions { get; }

    /// <summary>
    /// Gets whether the model supports requesting fewer dimensions through
    /// <see cref="EmbeddingGenerationOptions.Dimensions"/>.
    /// </summary>
    bool SupportsDimensionReduction { get; }

    /// <summary>
    /// Embedding implementations default to the embedding operation, including through <see cref="IModelInfo"/>.
    /// </summary>
    ModelOperations IModelInfo.Operations => ModelOperations.Embeddings;
}
