using Simulacrum.AI.Providers.Anthropic;
using Simulacrum.AI.Providers.Azure;
using Simulacrum.AI.Providers.DeepSeek;
using Simulacrum.AI.Providers.Google;
using Simulacrum.AI.Providers.LLama;
using Simulacrum.AI.Providers.OpenAI;
using Simulacrum.AI.Providers.OpenRouter;

namespace Simulacrum.AI;

/// <summary>
/// Model provider factory.
/// </summary>
public sealed class ModelProviderFactory : IModelProviderFactory
{
    /// <summary>
    /// Prevents default instance of ModelProviderFactory class from being created.
    /// </summary>
    private ModelProviderFactory()
    {
    }

    /// <summary>
    /// Gets factory singleton instance.
    /// </summary>
    public static IModelProviderFactory Default = new ModelProviderFactory();

    /// <summary>
    /// Creates a local LLaMA provider with typed configuration.
    /// </summary>
    /// <param name="options">LLama specific options.</param>
    public IModelProvider CreateLLamaProvider(LLamaProviderOptions options) => new LLamaModelProvider(options);

    /// <summary>
    /// Creates a cloud provider with explicit connection, chat protocol, and catalog configuration.
    /// </summary>
    /// <param name="provider">Cloud hosting service.</param>
    /// <param name="options">Cloud provider configuration.</param>
    /// <returns>Model provider instance.</returns>
    public IModelProvider CreateProvider(Provider provider, CloudProviderOptions options)
        => this.CreateProvider(provider, options, null);

    /// <summary>
    /// Creates a configured cloud provider with an optional transport owned by the caller.
    /// </summary>
    internal IModelProvider CreateProvider(Provider provider, CloudProviderOptions options, HttpClient? httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (provider != Provider.Azure && options.FoundryProjectEndpoint is not null)
        {
            throw new ArgumentException("FoundryProjectEndpoint is supported only by Azure.", nameof(options));
        }

        return provider switch
        {
            Provider.OpenAI => new OpenAIModelProvider(options, httpClient),
            Provider.Azure => new AzureModelProvider(options, httpClient),
            Provider.Anthropic => new AnthropicModelProvider(options, httpClient),
            Provider.Google => new GoogleModelProvider(options, httpClient),
            Provider.DeepSeek => new DeepSeekModelProvider(options, httpClient),
            Provider.OpenRouter => new OpenRouterModelProvider(options, httpClient),
            Provider.LLama => throw new NotSupportedException("Cloud provider configuration is not supported by local LLaMA. Use CreateLLamaProvider."),
            _ => throw new ArgumentException($"Unknown provider: {provider}.")
        };
    }

    /// <summary>
    /// Creates model provider instance.
    /// Reads connection settings from environment variables, including FOUNDRY_PROJECT_ENDPOINT for Azure discovery.
    /// </summary>
    /// <param name="provider">Provider type.</param>
    /// <returns>model provider instance.</returns>
    public IModelProvider CreateProvider(Provider provider)
    {
        if (provider == Provider.Anthropic)
        {
            return new AnthropicModelProvider();
        }

        if (provider is Provider.OpenAI)
        {
            return new OpenAIModelProvider();
        }

        if (provider is Provider.Azure)
        {
            return new AzureModelProvider();
        }

        if (provider is Provider.Google)
        {
            return new GoogleModelProvider();
        }

        if (provider is Provider.DeepSeek)
        {
            return new DeepSeekModelProvider();
        }

        if (provider is Provider.LLama)
        {
            return new LLamaModelProvider();
        }

        if (provider is Provider.OpenRouter)
        {
            return new OpenRouterModelProvider();
        }

        throw new ArgumentException($"Unknown provider: {provider}.");
    }

    /// <summary>
    /// Creates model provider instance.
    /// </summary>
    /// <param name="provider">Provider type.</param>
    /// <param name="apiKey">API key.</param>
    /// <param name="endpoint">Azure resource base URI; required for Azure and ignored by other providers.</param>
    /// <returns>model provider instance.</returns>
    public IModelProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null)
    {
        if (provider is Provider.Anthropic)
        {
            return new AnthropicModelProvider(apiKey);
        }

        if (provider is Provider.OpenAI)
        {
            return new OpenAIModelProvider(apiKey);
        }

        if (provider is Provider.Azure)
        {
            return new AzureModelProvider(apiKey, endpoint ?? throw new ArgumentException("Missing Azure endpoint."));
        }

        if (provider is Provider.Google)
        {
            return new GoogleModelProvider(apiKey);
        }

        if (provider is Provider.DeepSeek)
        {
            return new DeepSeekModelProvider(apiKey);
        }

        if (provider is Provider.LLama)
        {
            // Using apiKey parameter to pass models path for LLamaModelProvider
            return new LLamaModelProvider(apiKey);
        }

        if (provider is Provider.OpenRouter)
        {
            return new OpenRouterModelProvider(apiKey);
        }

        throw new ArgumentException($"Unknown provider: {provider}.");
    }
}
