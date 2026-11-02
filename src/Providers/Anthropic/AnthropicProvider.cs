using Anthropic;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Anthropic provider.
    /// </summary>
    internal class AnthropicProvider : AIProvider, IAIProvider
    {
        private readonly AnthropicClient client;

        public const string ApiKeyEnvVar = "ANTHROPIC_API_KEY";
        public const string AuthTokenEnvVar = "ANTHROPIC_AUTH_TOKEN";
        public const string BaseUrlEnvVar = "ANTHROPIC_BASE_URL";

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        public AnthropicProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar),
                SystemUtil.GetEnvironmentVariableValue(AuthTokenEnvVar), ReadBaseUrl())
        {
        }

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="authToken">Auth token.</param>
        /// <param name="baseUrl">Base URL.</param>
        public AnthropicProvider(string? apiKey, string? authToken, Uri? baseUrl)
            : this(apiKey, authToken, baseUrl, null)
        {
        }

        internal AnthropicProvider(string? apiKey, string? authToken, Uri? baseUrl, string? cacheDirectory)
            : base(Provider.Anthropic, ModelCatalogCache.Registry(Provider.Anthropic,
                ModelCatalogCache.NormalizeEndpoint(baseUrl ?? new Uri("https://api.anthropic.com/")),
                string.IsNullOrEmpty(apiKey) ? "token:" + authToken : "key:" + apiKey,
                () => ModelRegistry.Anthropic.AllModels, cacheDirectory))
        {
            this.client = this.CreateAnthropicClient(apiKey, authToken, baseUrl);
            this.InitializeModels(this.RefreshModelsAsync);
        }

        private static Uri? ReadBaseUrl()
        {
            string? url = SystemUtil.GetEnvironmentVariableValue(BaseUrlEnvVar);
            return url is null ? null : new Uri(url);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            // Nothing to release here
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync(CancellationToken cancellationToken)
        {
            this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(ModelRegistry.Anthropic.AllModels), cancellationToken);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            if (modelInfo.Provider != Provider.Anthropic)
            {
                throw new ArgumentException($"Model {modelInfo.Id} is not compatible with {this.Type} provider.", nameof(modelInfo));
            }

            return new AnthropicChatClient(this.client, modelInfo);
        }

        /// <summary>
        /// Creates Anthropic client.
        /// </summary>
        /// <param name="apiKey">API key or null.</param>
        /// <param name="authToken">Auth token or null.</param>
        /// <param name="baseUrl">Base URL or null.</param>
        /// <returns>Anthropic client.</returns>
        private AnthropicClient CreateAnthropicClient(string? apiKey, string? authToken, Uri? baseUrl)
        {
            if (string.IsNullOrEmpty(apiKey) && string.IsNullOrEmpty(authToken))
            {
                throw new ArgumentException("Missing Anthropic credentials.");
            }

            if (baseUrl is null)
            {
                return string.IsNullOrEmpty(apiKey)
                    ? new AnthropicClient { AuthToken = authToken }
                    : new AnthropicClient { ApiKey = apiKey };
            }

            return string.IsNullOrEmpty(apiKey)
                ? new AnthropicClient { AuthToken = authToken, BaseUrl = baseUrl.AbsoluteUri }
                : new AnthropicClient { ApiKey = apiKey, BaseUrl = baseUrl.AbsoluteUri };
        }
    }
}
