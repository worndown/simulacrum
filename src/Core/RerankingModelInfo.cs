using System.Collections.ObjectModel;

namespace Simulacrum.AI.Core;

/// <summary>
/// Metadata for a text reranking model that returns scalar relevance scores.
/// </summary>
public sealed class RerankingModelInfo : IRerankingModelInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RerankingModelInfo"/> class.
    /// </summary>
    /// <param name="publisher">Model developer.</param>
    /// <param name="id">Model request identifier.</param>
    /// <param name="name">Model display name.</param>
    /// <param name="contextLength">Positive input token limit.</param>
    /// <param name="properties">Additional properties, copied into a read-only dictionary.</param>
    public RerankingModelInfo(
        string publisher,
        string id,
        string name,
        int contextLength,
        IReadOnlyDictionary<string, object>? properties = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publisher);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contextLength, nameof(contextLength));

        this.Publisher = publisher.Trim();
        this.Id = id;
        this.Name = name;
        this.ContextLength = contextLength;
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
    /// Gets the reranking operation.
    /// </summary>
    public ModelOperations Operations => ModelOperations.Reranking;

    /// <summary>
    /// Gets zero because reranking models do not generate response tokens.
    /// </summary>
    public int MaxTokens => 0;

    /// <summary>
    /// Gets the maximum input token count.
    /// </summary>
    public int ContextLength { get; }

    /// <summary>
    /// Gets the advertised optional features.
    /// </summary>
    public Features Features => Features.None;

    /// <summary>
    /// Gets the text input modality.
    /// </summary>
    public Modalities InputModality => Modalities.Text;

    /// <summary>
    /// Gets the scalar relevance output modality.
    /// </summary>
    public Modalities OutputModality => Modalities.Scalar;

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
    /// Determines whether another reranking model has the same identity.
    /// </summary>
    /// <param name="other">The reranking model to compare.</param>
    /// <returns>Whether both models have the same identity.</returns>
    public bool Equals(RerankingModelInfo? other) => ModelInfoEqualityComparer.Instance.Equals(this, other);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => this.Equals(obj as IModelInfo);

    /// <inheritdoc/>
    public override int GetHashCode() => ModelInfoEqualityComparer.Instance.GetHashCode(this);

    /// <inheritdoc/>
    public override string ToString() => this.Name;

    /// <summary>
    /// Determines whether two reranking models have the same identity.
    /// </summary>
    /// <param name="left">The first model.</param>
    /// <param name="right">The second model.</param>
    /// <returns>Whether both models have the same identity.</returns>
    public static bool operator ==(RerankingModelInfo? left, RerankingModelInfo? right)
        => ModelInfoEqualityComparer.Instance.Equals(left, right);

    /// <summary>
    /// Determines whether two reranking models have different identities.
    /// </summary>
    /// <param name="left">The first model.</param>
    /// <param name="right">The second model.</param>
    /// <returns>Whether the models have different identities.</returns>
    public static bool operator !=(RerankingModelInfo? left, RerankingModelInfo? right) => !(left == right);
}
