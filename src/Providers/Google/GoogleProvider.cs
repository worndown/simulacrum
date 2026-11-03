using Google.GenAI;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Google.Interactions;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Google AI provider.
    /// </summary>
    internal class GoogleProvider : AIProvider, IAIProvider
    {
        private const string KeyEnvVar = "GEMINI_API_KEY";
        private readonly string apiKey;

        /// <summary>
        /// Initializes a new instance of the GoogleProvider class.
        /// </summary>
        public GoogleProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(KeyEnvVar) ?? throw new ArgumentException("Missing Gemini API key."))
        {
        }

        /// <summary>
        /// Initializes a new instance of the GoogleProvider class.
        /// </summary>
        /// <param name="apiKey">Gemini API key.</param>
        public GoogleProvider(string apiKey)
            : this(apiKey, null)
        {
        }

        internal GoogleProvider(string apiKey, string? cacheDirectory)
            : base(
                Provider.Google,
                ModelCatalogCache.Registry(
                    Provider.Google,
                    new Uri("https://generativelanguage.googleapis.com/"),
                    apiKey,
                    () => ModelRegistry.Google.AllModels,
                    cacheDirectory))
        {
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
            this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(ModelRegistry.Google.AllModels), cancellationToken);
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
            return new GoogleInteractionsChatClient(this.apiKey, modelInfo);
        }
    }
}
