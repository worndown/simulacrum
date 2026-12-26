using System.Collections.ObjectModel;

namespace Simulacrum.AI.Core;

/// <summary>
/// Metadata for a text embedding model.
/// </summary>
public sealed class EmbeddingModelInfo : IEmbeddingModelInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddingModelInfo"/> class.
    /// </summary>
    /// <param name="publisher">Model developer.</param>
    /// <param name="id">Model request identifier.</param>
    /// <param name="name">Model display name.</param>
    /// <param name="contextLength">Positive input token limit.</param>
    /// <param name="defaultDimensions">Positive default vector dimensions.</param>
    /// <param name="supportsDimensionReduction">Whether fewer vector dimensions can be requested.</param>
    /// <param name="properties">Additional properties, copied into a read-only dictionary.</param>
    public EmbeddingModelInfo(
        string publisher,
        string id,
        string name,
        int contextLength,
        int defaultDimensions,
        bool supportsDimensionReduction = false,
        IReadOnlyDictionary<string, object>? properties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publisher);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextLength, nameof(contextLength));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(defaultDimensions, nameof(defaultDimensions));

        this.Publisher = publisher.Trim();
        this.Id = id;
        this.Name = name;
        this.ContextLength = contextLength;
        this.DefaultDimensions = defaultDimensions;
        this.SupportsDimensionReduction = supportsDimensionReduction;
        this.Properties = properties is null
            ? null
            : new ReadOnlyDictionary<string, object>(new Dictionary<string, object>(properties));
    }

    /// <summary>
    /// Gets the model developer.
    /// </summary>
    public string Publisher { get; }

    /// <summary>
    /// Gets the model request identifier.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the model display name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the embedding operation.
    /// </summary>
    public ModelOperations Operations => ModelOperations.Embeddings;

    /// <summary>
    /// Gets zero because embedding models do not generate response tokens.
    /// </summary>
    public int MaxTokens => 0;

    /// <summary>
    /// Gets the maximum input token count.
    /// </summary>
    public int ContextLength { get; }

    /// <summary>
    /// Gets the default number of components in an embedding vector.
    /// </summary>
    public int DefaultDimensions { get; }

    /// <summary>
    /// Gets whether fewer vector dimensions can be requested.
    /// </summary>
    public bool SupportsDimensionReduction { get; }

    /// <summary>
    /// Gets the advertised optional features.
    /// </summary>
    public Features Features => Features.None;

    /// <summary>
    /// Gets the text input modality.
    /// </summary>
    public Modalities InputModality { get; internal set; } = Modalities.Text;

    /// <summary>
    /// Gets the vector output modality.
    /// </summary>
    public Modalities OutputModality => Modalities.Vector;

    /// <summary>
    /// Gets the copied read-only properties, or null when none were supplied.
    /// </summary>
    public IReadOnlyDictionary<string, object>? Properties { get; }

    /// <summary>
    /// Gets the unsupported reasoning capabilities.
    /// </summary>
    public ReasoningCapabilities Reasoning => ReasoningCapabilities.None;

    /// <summary>
    /// Determines equality using the existing publisher and request identifier identity.
    /// </summary>
    /// <param name="other">The model to compare.</param>
    /// <returns>Whether both models have the same identity.</returns>
    public bool Equals(IModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);

    /// <summary>
    /// Determines whether another embedding model has the same identity.
    /// </summary>
    /// <param name="other">The embedding model to compare.</param>
    /// <returns>Whether both models have the same identity.</returns>
    public bool Equals(EmbeddingModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);

    /// <inheritdoc/>
    public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);

    /// <inheritdoc/>
    public override string ToString() => this.Name;

    /// <summary>
    /// Determines whether two embedding models have the same identity.
    /// </summary>
    /// <param name="left">The first model.</param>
    /// <param name="right">The second model.</param>
    /// <returns>Whether both models have the same identity.</returns>
    public static bool operator ==(EmbeddingModelInfo? left, EmbeddingModelInfo? right)
        => ModelInfoEqualityComparer.Instance.Equals(left, right);

    /// <summary>
    /// Determines whether two embedding models have different identities.
    /// </summary>
    /// <param name="left">The first model.</param>
    /// <param name="right">The second model.</param>
    /// <returns>Whether the models have different identities.</returns>
    public static bool operator !=(EmbeddingModelInfo? left, EmbeddingModelInfo? right) => !(left == right);
}
