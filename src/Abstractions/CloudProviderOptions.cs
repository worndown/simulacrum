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
    /// Inference base URI; Azure uses a resource endpoint, independently of FoundryProjectEndpoint.
    /// Null uses the host default or AZURE_OPENAI_ENDPOINT for Azure.
    /// </summary>
    public Uri? Endpoint { get; init; }

    /// <summary>
    /// Microsoft Foundry project endpoint used for Azure deployment discovery.
    /// Must be an absolute HTTPS URI ending in /api/projects/{project}, without credentials, query or fragment.
    /// Requires Azure CLI authentication through az login. Inference credentials are optional for discovery.
    /// Explicit options do not read FOUNDRY_PROJECT_ENDPOINT; only CreateProvider(Provider.Azure) does.
    /// </summary>
    public Uri? FoundryProjectEndpoint { get; init; }

    /// <summary>
    /// Explicit chat protocol. Null uses the provider's default protocol.
    /// </summary>
    public ChatProtocol? ChatProtocol { get; init; }

    /// <summary>
    /// Catalog to snapshot instead of remote discovery, including when empty or refreshing.
    /// Null uses remote discovery where supported; Azure requires FoundryProjectEndpoint or a supplied catalog.
    /// </summary>
    public IReadOnlyList<ModelInfo>? Models { get; init; }
}
