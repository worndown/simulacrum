namespace Simulacrum.AI;

/// <summary>
/// Connection, chat protocol, and catalog configuration for a cloud provider.
/// </summary>
public sealed record CloudProviderOptions
{
    /// <summary>
    /// API key. Null reads the provider's environment variable.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// Provider base URI. Null uses the host default or the Azure endpoint environment variable.
    /// </summary>
    public Uri? Endpoint { get; init; }

    /// <summary>
    /// Explicit chat protocol. Null uses the provider's default protocol.
    /// </summary>
    public ChatProtocol? ChatProtocol { get; init; }

    /// <summary>
    /// Catalog to snapshot instead of remote discovery, including when empty or refreshing.
    /// Null uses remote discovery where supported; Azure requires a supplied catalog to list models.
    /// </summary>
    public IReadOnlyList<ModelInfo>? Models { get; init; }
}
