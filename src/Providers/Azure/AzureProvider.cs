using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    internal class AzureProvider : AIProvider, IAIProvider
    {
        private const string AzureKeyEnvVar = "AZURE_OPENAI_API_KEY";
        private const string AzureEndpointEnvVar = "AZURE_OPENAI_ENDPOINT";

        private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(10);
        private static readonly ClientRetryPolicy RetryPolicy = new ClientRetryPolicy();

        private readonly OpenAIClient client;

        /// <summary>
        /// Initializes a new instance of the AzureProvider class.
        /// </summary>
        public AzureProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(AzureKeyEnvVar) ?? throw new ArgumentException("Missing Azure OpenAI API key."), ReadEndpoint())
        {
        }

        /// <summary>
        /// Initializes a new instance of the AzureProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure endpoint URI.</param>
        public AzureProvider(string apiKey, Uri? endpoint) : this(apiKey, endpoint, null)
        {
        }

        internal AzureProvider(string apiKey, Uri? endpoint, string? cacheDirectory)
            : base(Provider.Azure, ModelCatalogCache.Registry(Provider.Azure, EffectiveEndpoint(endpoint), apiKey,
                () => ModelRegistry.AzureOpenAI.AllModels, cacheDirectory))
        {
            this.client = this.CreateClient(apiKey, endpoint);
            this.InitializeModels(this.RefreshModelsAsync);
        }

        private static Uri? ReadEndpoint()
        {
            string? endpoint = SystemUtil.GetEnvironmentVariableValue(AzureEndpointEnvVar);
            return endpoint is null ? null : new Uri(endpoint);
        }

        private static Uri EffectiveEndpoint(Uri? endpoint)
            => new(ModelCatalogCache.NormalizeEndpoint(endpoint ?? throw new ArgumentException("Missing Azure OpenAI endpoint.")), "openai/v1/");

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
            this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(ModelRegistry.AzureOpenAI.AllModels), cancellationToken);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            if (modelInfo.Provider != this.Type)
            {
                throw new ArgumentException($"Model {modelInfo.Provider}/{modelInfo.Id} is not compatible with {this.Type} provider.", nameof(modelInfo));
            }

            ResponsesClient chatClient = this.client.GetResponsesClient();
            return new OpenAIChatClient(chatClient, modelInfo);
        }

        /// <summary>
        /// Creates OpenAI client.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure endpoint.</param>
        /// <returns>Azure OpenAI client.</returns>
        private OpenAIClient CreateClient(string? apiKey, Uri? endpoint)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing Azure OpenAI API key.");
            }

            if (endpoint is null)
            {
                throw new ArgumentException("Missing Azure OpenAI endpoint");
            }

            endpoint = EffectiveEndpoint(endpoint);

            OpenAIClientOptions options = new OpenAIClientOptions
            {
                NetworkTimeout = OperationTimeout,
                RetryPolicy = RetryPolicy,
                Endpoint = endpoint
            };

            return new OpenAIClient(new ApiKeyCredential(apiKey), options);
        }
    }
}
