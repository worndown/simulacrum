namespace Simulacrum.AI.Core;

/// <summary>
/// Embedding generator base class.
/// </summary>
public abstract class EmbeddingGeneratorBase
{
    /// <summary>
    /// The default timeout for provider requests.
    /// </summary>
    protected static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Initializes a new instance of the EmbeddingClientBase class.
    /// </summary>
    /// <param name="modelInfo">Embedding model info.</param>
    /// <param name="provider"></param>
    protected EmbeddingGeneratorBase(IEmbeddingModelInfo modelInfo, Provider? provider)
    {
        this.ModelInfo = modelInfo;
        this.HostingProvider = provider;
    }

    /// <summary>
    /// Model information.
    /// </summary>
    public IEmbeddingModelInfo ModelInfo { get; protected init; }

    /// <summary>
    /// The hosting service, when known, independently of the model's publisher.
    /// </summary>
    protected Provider? HostingProvider { get; }

    /// <summary>
    /// Returns an endpoint URI whose path ends with a single slash.
    /// </summary>
    protected static Uri NormalizeEndpoint(Uri endpoint)
    {
        return new UriBuilder(endpoint)
        {
            Path = endpoint.AbsolutePath.TrimEnd('/') + "/"
        }.Uri;
    }

    /// <summary>Asks the chat client for an object of the specified type.</summary>
    /// <param name="serviceType">The type of object being requested.</param>
    /// <param name="serviceKey">An optional key that can be used to help identify the target service.</param>
    /// <returns>The found object, otherwise 'null'.</returns>
    /// <remarks>
    /// The purpose of this method is to allow for the retrieval of strongly typed services that might be provided by the chat client,
    /// including itself or any services it might be wrapping.
    /// </remarks>
    public object? GetService(Type serviceType, object? serviceKey = null)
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

        if (serviceType == typeof(IEmbeddingModelInfo))
        {
            return this.ModelInfo;
        }

        return null;
    }
}

