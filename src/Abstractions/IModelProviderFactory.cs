namespace Simulacrum.AI;

/// <summary>
/// Model provider factory.
/// </summary>
public interface IModelProviderFactory
{
    /// <summary>
    /// Creates a provider using environment settings. Azure also reads FOUNDRY_PROJECT_ENDPOINT for discovery.
    /// </summary>
    /// <param name="provider">Provider type.</param>
    /// <returns>model provider instance.</returns>
    IModelProvider CreateProvider(Provider provider);

    /// <summary>
    /// Creates model provider instance.
    /// </summary>
    /// <param name="provider">Provider type.</param>
    /// <param name="apiKey">API key.</param>
    /// <param name="endpoint">Azure resource base URI; required for Azure and ignored by other providers.</param>
    /// <returns>model provider instance.</returns>
    IModelProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null);

    /// <summary>
    /// Creates a cloud provider with explicit connection, chat protocol, and catalog configuration.
    /// Azure discovery requires an explicit CloudProviderOptions.FoundryProjectEndpoint or Models catalog;
    /// this overload does not read FOUNDRY_PROJECT_ENDPOINT.
    /// </summary>
    /// <param name="provider">Cloud hosting service.</param>
    /// <param name="options">Cloud provider configuration.</param>
    /// <returns>Model provider instance.</returns>
    IModelProvider CreateProvider(Provider provider, CloudProviderOptions options)
        => throw new NotSupportedException("This factory does not support cloud provider configuration.");

    /// <summary>
    /// Creates a local LLaMA provider with typed configuration.
    /// </summary>
    /// <param name="options">LLaMA provider options.</param>
    IModelProvider CreateLLamaProvider(LLamaProviderOptions options)
        => throw new NotSupportedException("This factory does not support typed LLaMA configuration.");
}
