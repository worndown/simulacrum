using Microsoft.Extensions.AI;
using Simulacrum.AI.Utilities;
using System.Text.Json;

namespace Simulacrum.AI.Providers
{
    internal class OpenRouterProvider : AIProvider, IAIProvider
    {
        private const string ModelsEndpoint = "models";

        public const string ApiKeyEnvVar = "OPENROUTER_API_KEY";

        private readonly OpenRouterRestClient client;

        /// <summary>
        /// Initializes a provider using the OpenRouter API key from the environment.
        /// </summary>
        public OpenRouterProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar) ?? throw new ArgumentException("Missing OpenRouter API key."))
        {
        }

        public OpenRouterProvider(string apiKey)
            : base(Provider.OpenRouter)
        {
            this.client = new OpenRouterRestClient(apiKey);
        }

        internal OpenRouterProvider(string apiKey, HttpClient httpClient)
            : base(Provider.OpenRouter)
        {
            ArgumentNullException.ThrowIfNull(httpClient);
            this.client = new OpenRouterRestClient(apiKey, httpClient);
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            this.client.Dispose();
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public async Task RefreshModelsAsync(CancellationToken cancellationToken)
        {
            List<OpenRouterModel> models = await this.GetModelList(cancellationToken).ConfigureAwait(false);

            // Discard batch models
            models.RemoveAll(m => m.Id.EndsWith(":batch"));

            // TODO: Convert to IModelInfo and populate SupportedModels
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

        /// <summary>
        /// Retrieves all pages of raw OpenRouter model metadata.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel requests and deserialization.</param>
        /// <returns>Models in API response order, before conversion to IModelInfo.</returns>
        internal async Task<List<OpenRouterModel>> GetModelList(CancellationToken cancellationToken = default)
        {
            List<OpenRouterModel> models = [];
            HashSet<Uri> visitedPages = [];
            string? endpoint = ModelsEndpoint;

            while (!string.IsNullOrWhiteSpace(endpoint))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!visitedPages.Add(this.client.ResolveEndpoint(endpoint)))
                {
                    throw new JsonException("OpenRouter returned a repeated model pagination URL.");
                }

                OpenRouterModelsResponse response = await this.client.SendAsync<OpenRouterModelsResponse>(
                    HttpMethod.Get, endpoint, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (response.Data is null || response.Data.Any(model => model is null))
                {
                    throw new JsonException("OpenRouter model responses must contain a non-null data array of model objects.");
                }

                models.AddRange(response.Data);
                endpoint = response.Links?.Next;
            }

            return models;
        }
    }
}
