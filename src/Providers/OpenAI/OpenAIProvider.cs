using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// OpenAI/Azure OpenAI provider.
    /// </summary>
    internal class OpenAIProvider : AIProvider, IAIProvider
    {
        private const string KeyEnvVar = "OPENAI_API_KEY";
        private const string EndpointEnvVar = "OPENAI_ENDPOINT";

        private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(10);
        private static readonly ClientRetryPolicy RetryPolicy = new ClientRetryPolicy();

        private readonly OpenAIClient client;

        /// <summary>
        /// Initializes a new instance of the OpenAIProvider class.
        /// </summary>
        public OpenAIProvider()
            : base(Provider.OpenAI)
        {
                string? apiKey = SystemUtil.GetEnvironmentVariableValue(KeyEnvVar);
                string? endpoint = SystemUtil.GetEnvironmentVariableValue(EndpointEnvVar);
                this.client = this.CreateClient(
                    apiKey,
                    endpoint is null ? null : new Uri(endpoint));
        }

        /// <summary>
        /// Initializes a new instance of the OpenAIProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="endpoint">Azure endpoint URI.</param>
        public OpenAIProvider(string apiKey, Uri? endpoint)
            : base(Provider.OpenAI)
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
            if (modelInfo.Provider != this.Type)
            {
                throw new ArgumentException($"Model {modelInfo.Provider}/{modelInfo.Id} is not compatible with {this.Type} provider.", nameof(modelInfo));
            }

            ResponsesClient chatClient = this.client.GetResponsesClient();
            return new OpenAIChatClient(chatClient, modelInfo);
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <param name="deploymentName">Model deployment name.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo, string deploymentName)
        {
            throw new NotImplementedException();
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
                throw new ArgumentException("Missing OpenAI API key.");
            }

            // TODO: move model list to here.
            this.SupportedModels = ModelRegistry.OpenAI.AllModels;

            OpenAIClientOptions options = new OpenAIClientOptions
            {
                NetworkTimeout = OperationTimeout,
                RetryPolicy = RetryPolicy
            };

            if (endpoint is not null)
            {
                options.Endpoint = endpoint;
            }

            return new OpenAIClient(new ApiKeyCredential(apiKey), options);
        }
    }
}
