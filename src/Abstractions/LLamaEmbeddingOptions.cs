namespace Simulacrum.AI;

/// <summary>
/// Execution settings for local embedding generation when generation is implemented.
/// </summary>
/// <remarks>
/// Generation produces one vector per input string. Per-token pooling and rank pooling are outside this contract.
/// Null sizes inherit model or runtime settings; explicit sizes must be positive.
/// </remarks>
public sealed record LLamaEmbeddingOptions
{
    /// <summary>
    /// Maximum input context size in tokens. Null inherits model or runtime settings; explicit values must be positive.
    /// </summary>
    public int? ContextSize { get; init; }

    /// <summary>
    /// Layers to offload: -1 for all layers, 0 for CPU, or a positive layer count.
    /// </summary>
    public int GpuLayerCount { get; init; } = -1;

    /// <summary>
    /// Logical batch size. Null inherits model or runtime settings; explicit values must be positive.
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>
    /// Physical micro-batch size. Null inherits model or runtime settings; explicit values must be positive.
    /// </summary>
    public int? MicroBatchSize { get; init; }

    /// <summary>
    /// Sequence pooling method. Auto inherits model or runtime settings.
    /// </summary>
    public LLamaEmbeddingPooling Pooling { get; init; } = LLamaEmbeddingPooling.Auto;

    /// <summary>
    /// Attention mode. Auto inherits model or runtime settings.
    /// </summary>
    public LLamaEmbeddingAttention Attention { get; init; } = LLamaEmbeddingAttention.Auto;

    /// <summary>
    /// Whether to apply L2 normalization to each output vector when generation is implemented.
    /// </summary>
    public bool Normalize { get; init; } = true;
}

/// <summary>
/// Pooling methods that produce one embedding vector per input string.
/// </summary>
public enum LLamaEmbeddingPooling
{
    /// <summary>
    /// Uses model or runtime settings.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Averages token embeddings.
    /// </summary>
    Mean = 1,

    /// <summary>
    /// Uses the classification token embedding.
    /// </summary>
    Cls = 2,

    /// <summary>
    /// Uses the last token embedding.
    /// </summary>
    Last = 3
}

/// <summary>
/// Attention modes for local embedding generation.
/// </summary>
public enum LLamaEmbeddingAttention
{
    /// <summary>
    /// Uses model or runtime settings.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Tokens attend only to preceding tokens and themselves.
    /// </summary>
    Causal = 1,

    /// <summary>
    /// Tokens can attend to the full input sequence.
    /// </summary>
    NonCausal = 2
}
