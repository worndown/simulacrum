using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Discovers supported models and creates clients configured for this provider's models.
/// </summary>
/// <remarks>
/// Await <see cref="GetModelsAsync"/> to discover models on the first call and reuse the cached
/// snapshot on subsequent calls. Request an explicit refresh to repeat discovery. You can create
/// cloud clients from exact IDs or known model definitions without discovery. Applications control persistence,
/// expiration, and offline access.
/// Cloud discovery uses the provider's configured endpoint through its SDK or the internal REST client.
/// A configured cloud catalog replaces remote discovery. Azure lists deployments using a separate
/// Foundry project endpoint and Azure CLI authentication, or a configured catalog; local LLaMA scans GGUF files.
/// Cloud client creation never requires discovery or registry membership. Azure inference requires an
/// API key and resource endpoint, independently of discovery configuration.
/// </remarks>
public interface IModelProvider : IDisposable
{
    /// <summary>
    /// Gets provider type.
    /// </summary>
    Provider Type { get; }

    /// <summary>
    /// Discovers models on the first call and returns a cached, immutable snapshot thereafter.
    /// </summary>
    /// <remarks>
    /// The snapshot includes chat, embedding, and reranking descriptors in discovery order, including
    /// distinct entries with duplicate IDs. Query individual operations with <see cref="ModelInfo.Supports"/>;
    /// support can be confirmed, unsupported, or unknown independently for each operation.
    /// Successful empty results are cached per provider instance. Concurrent initial calls share
    /// discovery; every explicit refresh performs its own serialized discovery. Ordinary calls return
    /// an existing snapshot immediately, including during a refresh. Failure or cancellation preserves
    /// the previous snapshot and leaves an unsuccessful first discovery uninitialized.
    /// A configured cloud catalog replaces discovery on both initial load and refresh.
    /// </remarks>
    /// <param name="refresh">Whether to perform fresh discovery and replace the cached snapshot.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation.</param>
    /// <returns>The immutable snapshot, which remains unchanged after later refreshes.</returns>
    Task<IReadOnlyList<ModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a chat client for a model hosted by this provider, using the provider's endpoint and chat protocol.
    /// </summary>
    /// <remarks>
    /// Cloud descriptors supply diagnostics without changing the request or requiring catalog membership.
    /// The same record can be passed to multiple operation factories on a host implementing them.
    /// Local LLaMA requires a complete descriptor, including a file path and context capacity.
    /// </remarks>
    /// <param name="modelInfo">Model information.</param>
    /// <returns>Ready to use instance of IChatClient.</returns>
    IChatClient GetChatClient(ModelInfo modelInfo);

    /// <summary>
    /// Creates a cloud chat client for an exact model or deployment ID without discovery.
    /// </summary>
    /// <remarks>Model metadata returned by IChatClient.GetService(typeof(ModelInfo)) is optional on this path.</remarks>
    /// <param name="modelId">Exact request ID.</param>
    /// <returns>A ready to use chat client.</returns>
    /// <exception cref="NotSupportedException">The provider requires a descriptor or does not implement chat.</exception>
    IChatClient GetChatClient(string modelId)
        => throw new NotSupportedException("ID-only chat client creation is not supported by this provider.");

    /// <summary>
    /// Creates a chat client for the specified model with the specified context size.
    /// </summary>
    /// <param name="modelInfo">Model information used to configure the chat client.</param>
    /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
    /// <returns>Ready to use instance of IChatClient.</returns>
    /// <remarks>
    /// This method is intended for local LLaMA models only, and will throw an exception if used with other providers.
    /// </remarks>
    IChatClient GetChatClient(ModelInfo modelInfo, int contextSize)
        => throw new NotSupportedException("Context size configuration is only supported for local LLaMA models.");

    /// <summary>
    /// Creates a local LLaMA chat client with the specified context size and GPU offload layer count.
    /// </summary>
    /// <param name="modelInfo">Model information.</param>
    /// <param name="contextSize">Maximum number of tokens in the context.</param>
    /// <param name="gpuLayerCount">Layers to offload: -1 for all layers, 0 for CPU, or a positive layer count.</param>
    /// <returns>A ready to use chat client.</returns>
    IChatClient GetChatClient(ModelInfo modelInfo, int contextSize, int gpuLayerCount)
        => throw new NotSupportedException("GPU offload configuration is only supported for local LLaMA models.");

    /// <summary>
    /// Creates an embedding generator for the specified model.
    /// </summary>
    /// <param name="modelInfo">Embedding model information.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(ModelInfo modelInfo)
        => throw new NotSupportedException("Embedding generation is not supported by this provider.");

    /// <summary>
    /// Creates a cloud embedding generator for an exact model or deployment ID without discovery.
    /// </summary>
    /// <param name="modelId">Exact request ID.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(string modelId)
        => throw new NotSupportedException("ID-only embedding generation is not supported by this provider.");

    /// <summary>
    /// Creates a local LLaMA embedding generator with the specified execution options.
    /// </summary>
    /// <param name="modelInfo">Discovered embedding model information.</param>
    /// <param name="options">Local embedding execution options.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(
        ModelInfo modelInfo, LLamaEmbeddingOptions options)
        => throw new NotSupportedException("Local embedding execution options are not supported by this provider.");

    /// <summary>
    /// Creates a text reranker for the specified model.
    /// </summary>
    /// <param name="modelInfo">Reranking model information.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    /// <exception cref="NotSupportedException">The provider does not support reranking.</exception>
    IReranker GetReranker(ModelInfo modelInfo)
        => throw new NotSupportedException("Reranking is not supported by this provider.");

    /// <summary>
    /// Creates a text reranker for an exact model or deployment ID without discovery.
    /// </summary>
    /// <param name="modelId">Exact request ID.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    IReranker GetReranker(string modelId)
        => throw new NotSupportedException("ID-only reranking is not supported by this provider.");

    /// <summary>
    /// Creates a local LLaMA text reranker with the specified execution options.
    /// </summary>
    /// <param name="modelInfo">Reranking model information.</param>
    /// <param name="options">Local reranking execution options.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    /// <exception cref="NotSupportedException">The provider does not support local reranking execution options.</exception>
    IReranker GetReranker(ModelInfo modelInfo, LLamaRerankingOptions options)
        => throw new NotSupportedException("Local reranking execution options are not supported by this provider.");
}

/// <summary>
/// Model hosting services and local execution runtimes, independent of model publishers.
/// </summary>
public enum Provider
{
    /// <summary>
    /// OpenAI's hosted models.
    /// </summary>
    OpenAI,

    /// <summary>
    /// Models deployed to an Azure resource.
    /// </summary>
    Azure,

    /// <summary>
    /// Anthropic's hosted models.
    /// </summary>
    Anthropic,

    /// <summary>
    /// Google's hosted models.
    /// </summary>
    Google,

    /// <summary>
    /// DeepSeek's hosted models.
    /// </summary>
    DeepSeek,

    /// <summary>
    /// Local GGUF models executed through the LLaMA runtime.
    /// </summary>
    LLama,

    /// <summary>
    /// Models hosted through OpenRouter.
    /// </summary>
    OpenRouter
}
