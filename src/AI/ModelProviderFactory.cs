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
    /// Creates model provider instance.
    /// Reads API key from environment variable.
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