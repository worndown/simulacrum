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
            : base(Provider.DeepSeek)
        {
            string? apiKey = SystemUtil.GetEnvironmentVariableValue(DeepSeekProvider.ApiKeyEnvVar);
            string? baseUrl = SystemUtil.GetEnvironmentVariableValue(DeepSeekProvider.BaseUrlEnvVar) ?? DeepSeekOpenAIEndpoint;
            this.client = this.CreateClient(apiKey, new Uri(baseUrl));
        }

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="authToken">Auth token.</param>
        /// <param name="baseUrl">Base URL.</param>
        public DeepSeekProvider(string? apiKey, string? authToken, Uri? baseUrl)
            : base(Provider.DeepSeek)
        {
            this.client = this.CreateClient(apiKey, baseUrl ?? new Uri(DeepSeekOpenAIEndpoint));
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            // Nothing to release here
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
        /// Creates a chat client for the specified model with the specified context size, and GPU offload layer count.
        /// </summary>
        /// <param name="modelInfo">Model information used to configure the chat client.</param>
        /// <param name="contextSize">Maximum number of tokens for the chat context.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        /// <remarks>
        /// This method is intended for local LLaMA models only, and will throw an exception if used with other providers.
        /// </remarks>
        public IChatClient GetChatClient(IModelInfo modelInfo, int contextSize)
        {
            throw new NotSupportedException("This method is intended for local LLaMA models only.");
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

            this.SupportedModels = ModelRegistry.DeepSeek.AllModels;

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
