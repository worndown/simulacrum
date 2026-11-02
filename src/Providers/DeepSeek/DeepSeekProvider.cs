using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Chat;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// DeepSeek provider. Using OpenAI API for completion.
    /// </summary>
    internal class DeepSeekProvider : AIProvider, IAIProvider
    {
        private const string DeepSeekOpenAIEndpoint = "https://api.deepseek.com";

        private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(10);
        private static readonly ClientRetryPolicy RetryPolicy = new ClientRetryPolicy();
        private readonly OpenAIClient client;

        public const string ApiKeyEnvVar = "DEEPSEEK_API_KEY";
        public const string BaseUrlEnvVar = "DEEPSEEK_BASE_URL";

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        public DeepSeekProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar), null, ReadBaseUrl())
        {
        }

        /// <summary>
        /// Initializes a new instance of the DeepSeekProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="authToken">Auth token.</param>
        /// <param name="baseUrl">Base URL.</param>
        public DeepSeekProvider(string? apiKey, string? authToken, Uri? baseUrl)
            : this(apiKey, authToken, baseUrl, null)
        {
        }

        internal DeepSeekProvider(string? apiKey, string? authToken, Uri? baseUrl, string? cacheDirectory)
            : base(Provider.DeepSeek, ModelCatalogCache.Registry(Provider.DeepSeek,
                ModelCatalogCache.NormalizeEndpoint(baseUrl ?? new Uri(DeepSeekOpenAIEndpoint)), apiKey,
                () => ModelRegistry.DeepSeek.AllModels, cacheDirectory))
        {
            this.client = this.CreateClient(apiKey, ModelCatalogCache.NormalizeEndpoint(baseUrl ?? new Uri(DeepSeekOpenAIEndpoint)));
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
            this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(ModelRegistry.DeepSeek.AllModels), cancellationToken);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            if (modelInfo.Provider != Provider.DeepSeek)
            {
                throw new ArgumentException($"Model {modelInfo.Id} is not compatible with {this.Type} provider.", nameof(modelInfo));
            }

            ChatClient chatClient = this.client.GetChatClient(modelInfo.Id);
            return new DeepSeekChatClient(chatClient, modelInfo);
        }

        /// <summary>
        /// Creates OpenAI client.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure endpoint.</param>
        /// <returns>OpenAI client.</returns>
        private OpenAIClient CreateClient(string? apiKey, Uri? endpoint)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing DeepSeek API key.");
            }

            if (endpoint is null)
            {
                throw new ArgumentException("Missing DeepSeek endpoint");
            }

            return new OpenAIClient(
                new ApiKeyCredential(apiKey),
                new OpenAIClientOptions
                {
                    Endpoint = endpoint,
                    NetworkTimeout = OperationTimeout,
                    RetryPolicy = RetryPolicy
                });
        }
    }
}
