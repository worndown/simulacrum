using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Anthropic provider.
    /// </summary>
    internal class AnthropicProvider : AIProvider, IAIProvider
    {
        private static readonly Uri BaseUri = new Uri("https://api.anthropic.com/");
        private readonly string apiKey;

        public const string ApiKeyEnvVar = "ANTHROPIC_API_KEY";

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        public AnthropicProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar))
        {
        }

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        /// <param name="apiKey">API key.</param>
        public AnthropicProvider(string? apiKey)
            : this(apiKey, null)
        {
        }

        internal AnthropicProvider(string? apiKey, string? cacheDirectory)
            : base(
                Provider.Anthropic,
                ModelCatalogCache.Registry(
                    Provider.Anthropic,
                    BaseUri,
                    apiKey,
                    () => ModelRegistry.Anthropic.AllModels,
                    cacheDirectory))
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing Anthropic API key.");
            }

            this.apiKey = apiKey;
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
            // TODO: fetch model list from the cloud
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
            this.EnsureModelProvider(modelInfo);
            return new AnthropicMessagesChatClient(this.apiKey, modelInfo);
        }
    }
}
