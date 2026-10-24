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
            : base(Provider.Anthropic)
        {
            string? apiKey = SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar);
            string? authToken = SystemUtil.GetEnvironmentVariableValue(AuthTokenEnvVar);
            string? baseUrl = SystemUtil.GetEnvironmentVariableValue(BaseUrlEnvVar);
            this.client = this.CreateAnthropicClient(apiKey, authToken, baseUrl is null ? null : new Uri(baseUrl));
        }

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <param name="authToken">Auth token.</param>
        /// <param name="baseUrl">Base URL.</param>
        public AnthropicProvider(string? apiKey, string? authToken, Uri? baseUrl)
            : base(Provider.Anthropic)
        {
            this.client = this.CreateAnthropicClient(apiKey, authToken, baseUrl);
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
            if (modelInfo.Provider != Provider.Anthropic)
            {
                throw new ArgumentException($"Model {modelInfo.Id} is not compatible with {this.Type} provider.", nameof(modelInfo));
            }

            return new AnthropicChatClient(this.client, modelInfo);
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
        /// Creates Anthropic client.
        /// </summary>
        /// <param name="apiKey">API key or null.</param>
        /// <param name="authToken">Auth token or null.</param>
        /// <param name="baseUrl">Base URL or null.</param>
        /// <returns>Anthropic client.</returns>
        private AnthropicClient CreateAnthropicClient(string? apiKey, string? authToken, Uri? baseUrl)
        {
            this.SupportedModels = ModelRegistry.Anthropic.AllModels;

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
