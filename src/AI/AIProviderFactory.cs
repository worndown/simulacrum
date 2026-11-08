using Simulacrum.AI.Providers;

namespace Simulacrum.AI
{
    /// <summary>
    /// AI provider factory.
    /// </summary>
    public sealed class AIProviderFactory : IAIProviderFactory
    {
        /// <summary>
        /// Prevents default instance of AIProviderFactory class from being created.
        /// </summary>
        private AIProviderFactory()
        {
        }

        /// <summary>
        /// Gets factory singleton instance.
        /// </summary>
        public static IAIProviderFactory Default = new AIProviderFactory();

        /// <summary>
        /// Creates a local LLaMA provider with typed configuration.
        /// </summary>
        /// <param name="options">LLama specific options.</param>
        public IAIProvider CreateLLamaProvider(LLamaProviderOptions options) => new LLamaProvider(options);

        /// <summary>
        /// Creates AI provider instance.
        /// Reads API key from environment variable.
        /// </summary>
        /// <param name="provider">Provider type.</param>
        /// <returns>AI provider instance.</returns>
        public IAIProvider CreateProvider(Provider provider)
        {
            if (provider == Provider.Anthropic)
            {
                return new AnthropicProvider();
            }

            if (provider is Provider.OpenAI)
            {
                return new OpenAIProvider();
            }

            if (provider is Provider.Azure)
            {
                return new AzureProvider();
            }

            if (provider is Provider.Google)
            {
                return new GoogleProvider();
            }

            if (provider is Provider.DeepSeek)
            {
                return new DeepSeekProvider();
            }

            if (provider is Provider.LLama)
            {
                return new LLamaProvider();
            }

            if (provider is Provider.OpenRouter)
            {
                return new OpenRouterProvider();
            }

            throw new ArgumentException($"Unknown provider: {provider}.");
        }

        /// <summary>
        /// Creates AI provider instance.
        /// </summary>
        /// <param name="provider">Provider type.</param>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure resource base URI; required for Azure and ignored by other providers.</param>
        /// <returns>AI provider instance.</returns>
        public IAIProvider CreateProvider(Provider provider, string apiKey, Uri? endpoint = null)
        {
            if (provider is Provider.Anthropic)
            {
                return new AnthropicProvider(apiKey);
            }

            if (provider is Provider.OpenAI)
            {
                return new OpenAIProvider(apiKey);
            }

            if (provider is Provider.Azure)
            {
                return new AzureProvider(apiKey, endpoint ?? throw new ArgumentException("Missing Azure endpoint."));
            }

            if (provider is Provider.Google)
            {
                return new GoogleProvider(apiKey);
            }

            if (provider is Provider.DeepSeek)
            {
                return new DeepSeekProvider(apiKey);
            }

            if (provider is Provider.LLama)
            {
                // Using apiKey parameter to pass models path for LLamaProvider
                return new LLamaProvider(apiKey);
            }

            if (provider is Provider.OpenRouter)
            {
                return new OpenRouterProvider(apiKey);
            }

            throw new ArgumentException($"Unknown provider: {provider}.");
        }
    }
}
