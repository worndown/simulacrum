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
            : base(Provider.Azure)
        {

                string? apiKey = SystemUtil.GetEnvironmentVariableValue(AzureKeyEnvVar);
                string? endpoint = SystemUtil.GetEnvironmentVariableValue(AzureEndpointEnvVar);
                this.client = this.CreateClient(
                    apiKey,
                    endpoint is null ? null : new Uri(endpoint));
        }

        /// <summary>
        /// Initializes a new instance of the AzureProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure endpoint URI.</param>
        public AzureProvider(string apiKey, Uri? endpoint)
            : base(Provider.Azure)
        {
            this.client = this.CreateClient(apiKey, endpoint);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            return this.GetChatClient(modelInfo, string.Empty);
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <param name="deploymentName">Model deployment name.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo, string deploymentName)
        {
            if (modelInfo.Provider != this.Type)
            {
                throw new ArgumentException($"Model {modelInfo.Provider}/{modelInfo.Id} is not compatible with {this.Type} provider.", nameof(modelInfo));
            }

            // TODO: AzureOpenAIClient uses 'null' for the deployment name and there's no way of passing it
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

            endpoint = new Uri(Path.Combine(endpoint.AbsoluteUri, "openai/v1/"));

            this.SupportedModels = ModelRegistry.AzureOpenAI.AllModels;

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
