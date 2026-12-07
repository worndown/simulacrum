namespace Simulacrum.AI;

/// <summary>
/// Execution settings for local embedding generation.
/// </summary>
/// <remarks>
/// Generation produces one vector per input string. Per-token pooling and rank pooling are outside this contract.
/// A null context size uses the model context length. Null batch and micro-batch sizes independently
/// retain SDK defaults, currently 512 each. Explicit sizes must be positive, and context size must
/// not exceed the model context length. Resolved batch sizes must be equal. Only normalized output is supported.
/// </remarks>
public sealed record LLamaEmbeddingOptions
{
    /// <summary>
    /// Maximum input context size in tokens. Null uses the model context length; explicit values must be positive
    /// and must not exceed that length. Inputs exceeding the configured context are rejected.
    /// </summary>
    public int? ContextSize { get; init; }

    /// <summary>
    /// Layers to offload: -1 for all layers, 0 for CPU, or a positive layer count.
    /// </summary>
    public int GpuLayerCount { get; init; } = -1;

    /// <summary>
    /// Logical batch size. Null retains the SDK default, currently 512. Explicit values must be positive.
    /// The resolved value must equal the resolved micro-batch size.
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>
    /// Physical micro-batch size. Null retains the SDK default, currently 512. Explicit values must be positive.
    /// The resolved value must equal the resolved logical batch size.
    /// </summary>
    public int? MicroBatchSize { get; init; }

    /// <summary>
    /// Sequence pooling method. Auto inherits native settings, which must resolve to Mean, Cls, or Last.
    /// Models that resolve to per-token pooling require an explicit supported sequence-pooling method.
    /// </summary>
    public LLamaEmbeddingPooling Pooling { get; init; } = LLamaEmbeddingPooling.Auto;

    /// <summary>
    /// Attention mode. Auto inherits model or runtime settings.
    /// </summary>
    public LLamaEmbeddingAttention Attention { get; init; } = LLamaEmbeddingAttention.Auto;

    /// <summary>
    /// Whether to L2-normalize each output vector. Only true is supported because the SDK always normalizes output.
    /// False is rejected with NotSupportedException before native initialization.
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
