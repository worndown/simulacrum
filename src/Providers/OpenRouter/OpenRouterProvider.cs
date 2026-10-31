using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    internal class OpenRouterProvider : AIProvider, IAIProvider
    {
        private const string BaseUri = "https://openrouter.ai/api/v1";
        private const string ModelsEndpoint = $"{BaseUri}/models";

        public const string ApiKeyEnvVar = "OPENROUTER_API_KEY";

        private readonly string apiKey;

        /// <summary>
        /// Initializes a new instance of the AIProvider class.
        /// </summary>
        public OpenRouterProvider()
            : base(Provider.OpenRouter)
        {
            this.apiKey = SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar) ?? throw new ArgumentException("Missing OpenRouter API key.");
        }

        public OpenRouterProvider(string apiKey)
            : base(Provider.OpenRouter)
        {
            this.apiKey = apiKey;
        }

        /// <summary>Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.</summary>
        public void Dispose()
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync()
        {
            // TODO: implement
            return Task.FromResult(true);
        }

        /// <summary>
        /// Creates a chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            throw new NotImplementedException();
        }
    }
}
