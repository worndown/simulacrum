using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Discovers supported models and creates clients configured for this provider's models.
/// </summary>
/// <remarks>
/// Await <see cref="GetModelsAsync"/> to discover models on the first call and reuse the cached
/// snapshot on subsequent calls. Request an explicit refresh to repeat discovery. You can create
/// clients from known model definitions without discovery. Applications control persistence,
/// expiration, and offline access.
/// Cloud discovery uses the provider's default base URI through its SDK or the internal REST client.
/// Azure uses the bundled model registry and a configured resource endpoint; local LLaMA scans GGUF files.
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
    /// distinct entries with duplicate IDs. Filter chat models by <see cref="ModelOperations.Chat"/>,
    /// embeddings by <see cref="IEmbeddingModelInfo"/>, and rerankers by <see cref="IRerankingModelInfo"/>.
    /// Successful empty results are cached per provider instance. Concurrent initial calls share
    /// discovery; every explicit refresh performs its own serialized discovery. Ordinary calls return
    /// an existing snapshot immediately, including during a refresh. Failure or cancellation preserves
    /// the previous snapshot and leaves an unsuccessful first discovery uninitialized.
    /// </remarks>
    /// <param name="refresh">Whether to perform fresh discovery and replace the cached snapshot.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation.</param>
    /// <returns>The immutable snapshot, which remains unchanged after later refreshes.</returns>
    Task<IReadOnlyList<IModelInfo>> GetModelsAsync(bool refresh = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a chat client for a model hosted by this provider, using the provider's endpoint and chat protocol.
    /// </summary>
    /// <param name="modelInfo">Model information.</param>
    /// <returns>Ready to use instance of IChatClient.</returns>
    IChatClient GetChatClient(IModelInfo modelInfo);

    /// <summary>
    /// Creates a chat client for the specified model with the specified context size.
    /// </summary>
    /// <param name="modelInfo">Model information used to configure the chat client.</param>
    /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
    /// <returns>Ready to use instance of IChatClient.</returns>
    /// <remarks>
    /// This method is intended for local LLaMA models only, and will throw an exception if used with other providers.
    /// </remarks>
    IChatClient GetChatClient(IModelInfo modelInfo, int contextSize)
        => throw new NotSupportedException("Context size configuration is only supported for local LLaMA models.");

    /// <summary>
    /// Creates a local LLaMA chat client with the specified context size and GPU offload layer count.
    /// </summary>
    /// <param name="modelInfo">Model information.</param>
    /// <param name="contextSize">Maximum number of tokens in the context.</param>
    /// <param name="gpuLayerCount">Layers to offload: -1 for all layers, 0 for CPU, or a positive layer count.</param>
    /// <returns>A ready to use chat client.</returns>
    IChatClient GetChatClient(IModelInfo modelInfo, int contextSize, int gpuLayerCount)
        => throw new NotSupportedException("GPU offload configuration is only supported for local LLaMA models.");

    /// <summary>
    /// Creates an embedding generator for the specified model.
    /// </summary>
    /// <param name="modelInfo">Embedding model information.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(IEmbeddingModelInfo modelInfo)
        => throw new NotSupportedException("Embedding generation is not supported by this provider.");

    /// <summary>
    /// Creates a local LLaMA embedding generator with the specified execution options.
    /// </summary>
    /// <param name="modelInfo">Discovered embedding model information.</param>
    /// <param name="options">Local embedding execution options.</param>
    /// <returns>An embedding generator that produces one vector per input string.</returns>
    IEmbeddingGenerator<string, Embedding<float>> GetEmbeddingGenerator(
        IEmbeddingModelInfo modelInfo, LLamaEmbeddingOptions options)
        => throw new NotSupportedException("Local embedding execution options are not supported by this provider.");

    /// <summary>
    /// Creates a text reranker for the specified model.
    /// </summary>
    /// <param name="modelInfo">Reranking model information.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    /// <exception cref="NotSupportedException">The provider does not support reranking.</exception>
    IReranker GetReranker(IRerankingModelInfo modelInfo)
        => throw new NotSupportedException("Reranking is not supported by this provider.");

    /// <summary>
    /// Creates a local LLaMA text reranker with the specified execution options.
    /// </summary>
    /// <param name="modelInfo">Reranking model information.</param>
    /// <param name="options">Local reranking execution options.</param>
    /// <returns>A ready to use reranker whose lifetime is owned by the caller.</returns>
    /// <exception cref="NotSupportedException">The provider does not support local reranking execution options.</exception>
    IReranker GetReranker(IRerankingModelInfo modelInfo, LLamaRerankingOptions options)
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
