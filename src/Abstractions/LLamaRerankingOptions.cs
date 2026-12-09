namespace Simulacrum.AI;

/// <summary>
/// Execution settings for local GGUF text reranking.
/// </summary>
/// <remarks>
/// Null batch and micro-batch sizes independently use SDK defaults, currently 512 each.
/// Explicit sizes must be positive, and the resolved micro-batch size must not exceed the logical batch size.
/// Model profiles determine pooling, attention, and any additional batch requirements.
/// Causal profiles may evaluate a complete prepared pair in chunks; noncausal profiles may require equal
/// batches and full-pair evaluation. The complete prepared input must fit the effective context;
/// document content is not automatically truncated or split. Settings are validated before native initialization.
/// </remarks>
public sealed record LLamaRerankingOptions
{
    /// <summary>
    /// Gets the maximum context size in tokens. Null uses the model's advertised context length.
    /// Explicit values must be positive and must not exceed that length.
    /// </summary>
    public int? ContextSize { get; init; }

    /// <summary>
    /// Gets the number of layers to offload: -1 for all layers, 0 for CPU, or a positive layer count.
    /// Values less than -1 are invalid.
    /// </summary>
    public int GpuLayerCount { get; init; } = -1;

    /// <summary>
    /// Gets the logical batch size. Null uses the SDK default, currently 512; explicit values must be positive.
    /// </summary>
    public int? BatchSize { get; init; }

    /// <summary>
    /// Gets the physical micro-batch size. Null uses the SDK default, currently 512; explicit values must be positive.
    /// The resolved size must not exceed the resolved logical batch size, subject to model profile requirements.
    /// </summary>
    public int? MicroBatchSize { get; init; }
}
