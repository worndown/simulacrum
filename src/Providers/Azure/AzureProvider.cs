using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Azure provider.
    /// </summary>
    internal class AzureProvider : AIProvider, IAIProvider
    {
        private const string AzureKeyEnvVar = "AZURE_OPENAI_API_KEY";
        private const string AzureEndpointEnvVar = "AZURE_OPENAI_ENDPOINT";

        private readonly string apiKey;
        private readonly Uri endpoint;

        /// <summary>
        /// Initializes a new instance of the AzureProvider class.
        /// </summary>
        public AzureProvider()
            : this(
                SystemUtil.GetEnvironmentVariableValue(AzureKeyEnvVar) ?? throw new ArgumentException("Missing Azure OpenAI API key."),
                ReadEndpoint())
        {
        }

        /// <summary>
        /// Initializes a new instance of the AzureProvider class.
        /// </summary>
        /// <param name="apiKey">Azure API key.</param>
        /// <param name="endpoint">Azure endpoint URI.</param>
        public AzureProvider(string apiKey, Uri endpoint)
            : this(apiKey, endpoint, null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the AzureProvider class.
        /// </summary>
        /// <param name="apiKey">Azure API key.</param>
        /// <param name="endpoint">Azure endpoint.</param>
        /// <param name="cacheDirectory">Path to model cache directory.</param>
        internal AzureProvider(string apiKey, Uri endpoint, string? cacheDirectory)
            : base(
                Provider.Azure,
                ModelCatalogCache.Registry(
                    Provider.Azure,
                    endpoint,
                    apiKey,
                    () => ModelRegistry.OpenAI.AllModels,
                    cacheDirectory))
        {
            this.apiKey = apiKey;
            this.endpoint = new UriBuilder(endpoint) { Path = endpoint.AbsolutePath.TrimEnd('/') + "/" }.Uri;
            this.InitializeModels(this.RefreshModelsAsync);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync(CancellationToken cancellationToken)
        {
            this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(ModelRegistry.OpenAI.AllModels), cancellationToken);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            ArgumentNullException.ThrowIfNull(modelInfo);

            if (StringComparer.OrdinalIgnoreCase.Equals(modelInfo.Publisher, ModelPublishers.OpenAI))
            {
                return new OpenAIResponsesChatClient(
                    new Uri(this.endpoint, "openai/v1/"),
                    this.apiKey,
                    modelInfo, Provider.Azure);
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(modelInfo.Publisher, ModelPublishers.Anthropic))
            {
                return new AnthropicMessagesChatClient(
                    new Uri(this.endpoint, "anthropic/v1/"),
                    this.apiKey,
                    modelInfo, Provider.Azure);
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(modelInfo.Publisher, ModelPublishers.DeepSeek))
            {
                return new OpenAICompletionsChatClient(
                    new Uri(this.endpoint, "openai/v1/"),
                    this.apiKey,
                    modelInfo, Provider.Azure);
            }

            throw new NotSupportedException($"Azure has no configured chat protocol for publisher '{modelInfo.Publisher}'.");
        }

        private static Uri ReadEndpoint()
        {
            string endpoint = SystemUtil.GetEnvironmentVariableValue(AzureEndpointEnvVar) ?? throw new ArgumentException("Missing Azure endpoint.");
            return new Uri(endpoint);
        }
    }
}
