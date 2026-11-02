using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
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

        private static readonly Uri BaseUri = new Uri("https://api.openai.com/v1/");
        private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(10);
        private static readonly ClientRetryPolicy RetryPolicy = new ClientRetryPolicy();

        private readonly OpenAIClient client;
        private readonly RestClient restClient;

        /// <summary>
        /// Initializes a new instance of the OpenAIProvider class.
        /// </summary>
        public OpenAIProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(KeyEnvVar) ?? throw new ArgumentException("Missing OpenAI API key."), ReadEndpoint())
        {
        }

        /// <summary>Creates a provider using explicit credentials and an optional API endpoint.</summary>
        public OpenAIProvider(string apiKey, Uri? endpoint)
            : this(apiKey, endpoint, null)
        {
        }

        internal OpenAIProvider(string apiKey, Uri? endpoint, HttpClient? httpClient, string? cacheDirectory = null)
            : base(Provider.OpenAI, CreateModelCache(apiKey, endpoint, cacheDirectory))
        {
            Uri effectiveEndpoint = EffectiveEndpoint(endpoint);
            this.client = this.CreateClient(apiKey, effectiveEndpoint);
            this.restClient = new RestClient(effectiveEndpoint, apiKey, httpClient);
            try { this.InitializeModels(this.RefreshModelsAsync); }
            catch { this.restClient.Dispose(); throw; }
        }

        private static Uri? ReadEndpoint()
        {
            string? endpoint = SystemUtil.GetEnvironmentVariableValue(EndpointEnvVar);
            return endpoint is null ? null : new Uri(endpoint);
        }

        private static Uri EffectiveEndpoint(Uri? endpoint)
            => ModelCatalogCache.NormalizeEndpoint(endpoint ?? BaseUri);

        internal static ModelCatalogCache CreateModelCache(string apiKey, Uri? endpoint, string? cacheDirectory = null)
            => ModelCatalogCache.Cloud(Provider.OpenAI, EffectiveEndpoint(endpoint), apiKey, payload =>
            {
                string[] responses = payload.GetProperty("responses").Deserialize<string[]>(ModelCatalogCache.JsonOptions)
                    ?? throw new JsonException("Missing cached OpenAI response.");
                if (responses.Length != 1) throw new JsonException("Expected one OpenAI model response.");
                OpenAIModelsResponse response = JsonSerializer.Deserialize<OpenAIModelsResponse>(responses[0], ModelCatalogCache.JsonOptions)
                    ?? throw new JsonException("Missing OpenAI model response.");
                return ConvertModels(response, CancellationToken.None);
            }, cacheDirectory);

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            this.restClient.Dispose();
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync(CancellationToken cancellationToken)
            => this.RefreshModelCatalogAsync(this.EnumerateModelsAsync, cancellationToken);

        private async Task<ModelCatalog> EnumerateModelsAsync(CancellationToken cancellationToken)
        {
            JsonResponse<OpenAIModelsResponse> response = await this.restClient.SendWithJsonAsync<OpenAIModelsResponse>(
                HttpMethod.Get, "models", cancellationToken: cancellationToken).ConfigureAwait(false);
            IReadOnlyList<IModelInfo> models = ConvertModels(response.Value, cancellationToken);
            return new(models, JsonSerializer.SerializeToElement(new { responses = new[] { response.Json } }, ModelCatalogCache.JsonOptions));
        }

        private static IReadOnlyList<IModelInfo> ConvertModels(OpenAIModelsResponse response, CancellationToken cancellationToken)
        {
            if (response.Data is null)
            {
                throw new JsonException("OpenAI model responses must contain a non-null data array of model objects.");
            }

            Dictionary<string, IModelInfo> registeredModels = ModelRegistry.OpenAI.AllModels
                .ToDictionary(model => model.Id, StringComparer.Ordinal);
            List<IModelInfo> supportedModels = [];
            foreach (OpenAIModel model in response.Data)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (model is null || string.IsNullOrWhiteSpace(model.Id))
                {
                    throw new JsonException("OpenAI model responses must contain model objects with non-empty IDs.");
                }

                // Use the registry for capabilities absent from the API response.
                if (registeredModels.TryGetValue(model.Id, out IModelInfo? modelInfo))
                {
                    supportedModels.Add(modelInfo);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return supportedModels.ToArray();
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
                throw new ArgumentException("Missing OpenAI API key.");
            }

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
