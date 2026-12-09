namespace Simulacrum.AI.Core;

/// <summary>
/// Provides model metadata, hosting-provider metadata, and service discovery for rerankers.
/// </summary>
public abstract class RerankerBase : IReranker
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RerankerBase"/> class.
    /// </summary>
    /// <param name="modelInfo">Reranking model information.</param>
    /// <param name="provider">The hosting provider, independently of the model's publisher.</param>
    /// <param name="providerUri">The hosting provider endpoint, when known.</param>
    protected RerankerBase(IRerankingModelInfo modelInfo, Provider? provider = null, Uri? providerUri = null)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);

        this.ModelInfo = modelInfo;
        this.HostingProvider = provider;
        this.ClientMetadata = new RerankerMetadata(provider?.ToString() ?? providerUri?.Host,
            providerUri, modelInfo.Id);
    }

    /// <summary>
    /// Gets the configured reranking model information.
    /// </summary>
    public IRerankingModelInfo ModelInfo { get; }

    /// <summary>
    /// Gets the hosting service, when known, independently of the model's publisher.
    /// </summary>
    protected Provider? HostingProvider { get; }

    /// <summary>
    /// Gets the hosting metadata for this reranker.
    /// </summary>
    protected RerankerMetadata ClientMetadata { get; }

    /// <inheritdoc/>
    public abstract Task<RerankResponse> RerankAsync(
        string query,
        IEnumerable<string> documents,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the reranker itself, its model descriptor, or its hosting metadata.
    /// </summary>
    /// <param name="serviceType">The requested service type.</param>
    /// <param name="serviceKey">An optional key; only a null key is supported.</param>
    /// <returns>The requested service, or null for an unsupported type or key.</returns>
    /// <remarks>Mutable native contexts are not exposed by this implementation.</remarks>
    /// <exception cref="ArgumentNullException">The service type is null.</exception>
    public virtual object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceKey is not null)
        {
            return null;
        }

        if (serviceType.IsInstanceOfType(this))
        {
            return this;
        }

        if (serviceType == typeof(IRerankingModelInfo) || serviceType == typeof(IModelInfo))
        {
            return this.ModelInfo;
        }

        if (serviceType == typeof(RerankerMetadata))
        {
            return this.ClientMetadata;
        }

        return null;
    }

    /// <inheritdoc/>
    public abstract void Dispose();
}
