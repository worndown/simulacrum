using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// DeepSeek provider. Using OpenAI API for completion.
    /// </summary>
    internal class DeepSeekProvider : AIProvider, IAIProvider
    {
        private static readonly Uri BaseUri = new Uri("https://api.deepseek.com/");
        private readonly string apiKey;

        public const string ApiKeyEnvVar = "DEEPSEEK_API_KEY";

        /// <summary>
        /// Initializes a new instance of the AnthropicProvider class.
        /// </summary>
        public DeepSeekProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar), null)
        {
        }

        public DeepSeekProvider(string apiKey)
            : this(apiKey, null)
        {
        }

        internal DeepSeekProvider(string? apiKey, string? cacheDirectory)
            : base(
                Provider.DeepSeek,
                ModelCatalogCache.Registry(
                    Provider.DeepSeek,
                    BaseUri,
                    apiKey,
                    () => ModelRegistry.DeepSeek.AllModels,
                    cacheDirectory))
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing DeepSeek API key.");
            }

            this.apiKey = apiKey;
            this.InitializeModels(this.RefreshModelsAsync);
        }


        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            // Nothing to release here
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync(CancellationToken cancellationToken)
        {
            this.RefreshModelCatalog(() => ModelCatalogCache.RegistryCatalog(ModelRegistry.DeepSeek.AllModels), cancellationToken);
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

            // TODO: DeepSeek supports responses API now, but there's some issues with thinking
            return new OpenAICompletionsChatClient(BaseUri, this.apiKey, modelInfo);
        }
    }
}
