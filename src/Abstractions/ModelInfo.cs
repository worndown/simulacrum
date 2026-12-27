namespace Simulacrum.AI;

/// <summary>
/// Immutable metadata for a model, independently of its hosting service.
/// </summary>
/// <param name="Id">The exact identifier used in provider requests.</param>
public sealed record ModelInfo(string Id)
{
    /// <summary>
    /// The exact request identifier. Blank identifiers are invalid.
    /// </summary>
    public string Id
    {
        get;
        init => field = ValidateId(value);
    } = ValidateId(Id);

    /// <summary>
    /// The display name, defaulting to the identifier.
    /// </summary>
    public string Name { get; init; } = Id;

    /// <summary>
    /// The model developer, when known.
    /// </summary>
    public string? Publisher { get; init; }

    /// <summary>
    /// The positive context capacity, when known.
    /// </summary>
    public int? ContextLength
    {
        get;
        init => field = ModelMetadataSnapshot.Positive(value, nameof(this.ContextLength));
    }

    /// <summary>
    /// The positive output capacity, when known for a generating model. This does not set a request budget.
    /// </summary>
    public int? MaxOutputTokens
    {
        get;
        init => field = ModelMetadataSnapshot.Positive(value, nameof(this.MaxOutputTokens));
    }

    /// <summary>
    /// Independent operation and function support.
    /// </summary>
    public ModelCapabilities Capabilities
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(this.Capabilities));
    } = new();

    /// <summary>
    /// Advertised input modalities, when known.
    /// </summary>
    public Modalities? InputModality { get; init; }

    /// <summary>
    /// Advertised output modalities, when known.
    /// </summary>
    public Modalities? OutputModality { get; init; }

    /// <summary>
    /// Advertised reasoning controls.
    /// </summary>
    public ReasoningCapabilities Reasoning
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(this.Reasoning));
    } = new();

    /// <summary>
    /// Optional embedding details; these do not imply operation support.
    /// </summary>
    public EmbeddingModelDetails? Embedding { get; init; }

    /// <summary>
    /// Optional reranking details; runtime results determine the actual score kind.
    /// </summary>
    public RerankingModelDetails? Reranking { get; init; }

    /// <summary>
    /// Advertised chat protocols, independently of operation support.
    /// </summary>
    public IReadOnlyList<ChatProtocol>? SupportedChatProtocols
    {
        get;
        init => field = value is null ? null : Array.AsReadOnly(value.ToArray());
    }

    /// <summary>
    /// Provider metadata with recursively copied, read-only collections.
    /// </summary>
    public IReadOnlyDictionary<string, object>? Properties
    {
        get;
        init => field = value is null ? null : ModelMetadataSnapshot.Dictionary(value);
    }

    /// <summary>
    /// Returns confirmed support, confirmed lack of support, or unknown for one operation.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The argument is not an individual operation.</exception>
    public bool? Supports(ModelOperations operation) => operation switch
    {
        ModelOperations.Chat => this.Capabilities.Chat,
        ModelOperations.Embeddings => this.Capabilities.Embeddings,
        ModelOperations.Reranking => this.Capabilities.Reranking,
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Specify one model operation.")
    };

    private static string ValidateId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, nameof(Id));
        return value;
    }
}

/// <summary>
/// Independent support flags. Null means unknown.
/// </summary>
public sealed record ModelCapabilities
{
    /// <summary>
    /// Whether chat is supported.
    /// </summary>
    public bool? Chat { get; init; }
    
    /// <summary>
    /// Whether embedding generation is supported.
    /// </summary>
    public bool? Embeddings { get; init; }
    
    /// <summary>
    /// Whether reranking is supported.
    /// </summary>
    public bool? Reranking { get; init; }
    
    /// <summary>
    /// Whether function calling is supported.
    /// </summary>
    public bool? Functions { get; init; }
}

/// <summary>
/// Optional metadata for embedding generation.
/// </summary>
public sealed record EmbeddingModelDetails
{
    /// <summary>
    /// The positive default vector width, when known.
    /// </summary>
    public int? DefaultDimensions
    {
        get;
        init => field = ModelMetadataSnapshot.Positive(value, nameof(this.DefaultDimensions));
    }

    /// <summary>
    /// Whether fewer dimensions can be requested, when known.
    /// </summary>
    public bool? SupportsDimensionReduction { get; init; }
}

/// <summary>
/// Optional metadata for reranking.
/// </summary>
public sealed record RerankingModelDetails
{
    /// <summary>
    /// The advertised score kind, when known.
    /// </summary>
    public RerankScoreKind? ScoreKind { get; init; }
}
