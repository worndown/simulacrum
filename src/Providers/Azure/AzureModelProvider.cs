namespace Simulacrum.AI.Providers.Azure;

/// <summary>
/// Azure provider with explicitly configured deployment catalogs and chat protocols.
/// </summary>
internal class AzureModelProvider : CloudModelProvider, IModelProvider
{
    /// <summary>
    /// Initializes a provider using Azure credentials and endpoint from the environment.
    /// </summary>
    public AzureModelProvider()
        : this(new CloudProviderOptions())
    {
    }

    /// <summary>
    /// Initializes an Azure provider with explicit credentials and resource endpoint.
    /// </summary>
    public AzureModelProvider(string apiKey, Uri endpoint)
        : this(new CloudProviderOptions { ApiKey = apiKey, Endpoint = endpoint })
    {
    }

    /// <summary>
    /// Initializes a provider with cloud connection and catalog configuration.
    /// </summary>
    internal AzureModelProvider(CloudProviderOptions options, HttpClient? httpClient = null)
        : base(Provider.Azure, options, httpClient)
    {
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>
    /// Reports that Azure deployment enumeration requires an explicitly configured catalog.
    /// </summary>
    protected override Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
        => throw new NotSupportedException("Azure does not support remote model discovery. Supply CloudProviderOptions.Models to list deployment IDs.");
}
