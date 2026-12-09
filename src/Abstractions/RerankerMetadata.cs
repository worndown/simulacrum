namespace Simulacrum.AI;

/// <summary>
/// Describes a reranker's hosting provider and default model.
/// </summary>
public sealed class RerankerMetadata
{
    /// <summary>
    /// Initializes metadata for a reranker.
    /// </summary>
    /// <param name="providerName">The hosting provider name, or null if unknown.</param>
    /// <param name="providerUri">The provider URI, or null if unavailable.</param>
    /// <param name="defaultModelId">The default model identifier, or null if unknown.</param>
    public RerankerMetadata(string? providerName = null, Uri? providerUri = null, string? defaultModelId = null)
    {
        this.ProviderName = providerName;
        this.ProviderUri = providerUri;
        this.DefaultModelId = defaultModelId;
    }

    /// <summary>
    /// Gets the hosting provider name.
    /// </summary>
    public string? ProviderName { get; }

    /// <summary>
    /// Gets the provider URI, when available.
    /// </summary>
    public Uri? ProviderUri { get; }

    /// <summary>
    /// Gets the default model identifier.
    /// </summary>
    public string? DefaultModelId { get; }
}
