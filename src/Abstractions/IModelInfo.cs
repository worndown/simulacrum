namespace Simulacrum.AI;

/// <summary>
/// Model information.
/// </summary>
public interface IModelInfo : IEquatable<IModelInfo>
{
    /// <summary>
    /// The developer of the model.
    /// </summary>
    public string Publisher { get; }

    /// <summary>
    /// Display model name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Model or deployment identifier sent unchanged to the hosting service.
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// Gets the supported operations. Existing model implementations default to chat.
    /// </summary>
    public ModelOperations Operations => ModelOperations.Chat;

    /// <summary>
    /// An upper bound on how many tokens the model may generate in a single response. 
    /// </summary>
    public int MaxTokens { get; }

    /// <summary>
    /// The maximum amount of tokens the model can consider at once.
    /// </summary>
    public int ContextLength { get; }

    /// <summary>
    /// Supported features.
    /// </summary>
    public Features Features { get; }

    /// <summary>
    /// Supported input modalities.
    /// </summary>
    public Modalities InputModality { get; }

    /// <summary>
    /// Supported output modalities.
    /// </summary>
    public Modalities OutputModality { get; }

    /// <summary>
    /// Additional read-only properties for the model.
    /// </summary>
    public IReadOnlyDictionary<string, object>? Properties { get; }

    /// <summary>
    /// The reasoning capabilities for this model.
    /// </summary>
    public ReasoningCapabilities Reasoning { get; }
}

/// <summary>
/// Input and output modalities.
/// </summary>
[Flags]
public enum Modalities
{
    /// <summary>
    /// Modality is not defined.
    /// </summary>
    Undefined = 0,

    /// <summary>
    /// Text content.
    /// </summary>
    Text = 1,

    /// <summary>
    /// Image content.
    /// </summary>
    Image = 2,

    /// <summary>
    /// Audio content.
    /// </summary>
    Audio = 4,

    /// <summary>
    /// Video content.
    /// </summary>
    Video = 8,

    /// <summary>
    /// PDF documents.
    /// </summary>
    Pdf = 16,

    /// <summary>
    /// File attachments.
    /// </summary>
    File = 32,

    /// <summary>
    /// Embedding vectors.
    /// </summary>
    Vector = 64,

    /// <summary>
    /// Scalar numeric output, such as a candidate relevance score from a reranker.
    /// </summary>
    Scalar = 128,
}

/// <summary>
/// Supported features.
/// </summary>
[Flags]
public enum Features
{
    /// <summary>
    /// No optional features are advertised.
    /// </summary>
    None = 0,

    /// <summary>
    /// Function calling is supported.
    /// </summary>
    Functions = 1
}
