using Google.GenAI;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Google AI provider.
    /// </summary>
    internal class GoogleProvider : AIProvider, IAIProvider
    {
        private const string KeyEnvVar = "GEMINI_API_KEY";

        private readonly Client client;

        /// <summary>
        /// Initializes a new instance of the GoogleProvider class.
        /// </summary>
        public GoogleProvider()
            : base(Provider.Google)
        {
            string? apiKey = SystemUtil.GetEnvironmentVariableValue(KeyEnvVar);
            this.client = CreateClient(apiKey);
        }

        /// <summary>
        /// Initializes a new instance of the GoogleProvider class.
        /// </summary>
        /// <param name="apiKey">Gemini API key.</param>
        public GoogleProvider(string apiKey)
            : base(Provider.Google)
        {
            this.client = CreateClient(apiKey);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            this.client.Dispose();
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            return new GoogleChatClient(this.client, modelInfo);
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
        /// Creates an instance of google gen AI client.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        /// <returns>Google gen AI client instance.</returns>
        private static Client CreateClient(string? apiKey)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing Gemini API key.", nameof(apiKey));
            }

            return new Client(vertexAI: false, apiKey: apiKey);
        }
    }
}
