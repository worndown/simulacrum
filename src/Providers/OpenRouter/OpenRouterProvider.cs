using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// OpenRouter provider with cloud model discovery and persistent model metadata caching.
    /// </summary>
    internal class OpenRouterProvider : AIProvider, IAIProvider
    {
        private const string ModelsEndpoint = "models";
        public const string ApiKeyEnvVar = "OPENROUTER_API_KEY";
        private static readonly Uri BaseUri = new("https://openrouter.ai/api/v1/");
        private static readonly Uri BaseUriAnthropicMessages = new("https://openrouter.ai/api/");
        private readonly string apiKey;
        private readonly RestClient client;

        /// <summary>
        /// Initializes a provider using the OpenRouter API key from the environment.
        /// </summary>
        public OpenRouterProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar) ?? throw new ArgumentException("Missing OpenRouter API key."))
        {
        }

        /// <summary>
        /// Initializes an OpenRouter provider with the specified API key.
        /// </summary>
        /// <param name="apiKey">OpenRouter API key.</param>
        public OpenRouterProvider(string apiKey) 
            : this(apiKey, null)
        {
        }

        /// <summary>
        /// Initializes an OpenRouter provider with an optional HTTP client and model cache directory.
        /// </summary>
        /// <param name="apiKey">OpenRouter API key.</param>
        /// <param name="httpClient">HTTP client to use, or <see langword="null"/> to create one.</param>
        /// <param name="cacheDirectory">Cache directory, or <see langword="null"/> to use the default application data directory.</param>
        /// <remarks>The caller retains ownership of a supplied HTTP client.</remarks>
        public OpenRouterProvider(string apiKey, HttpClient? httpClient, string? cacheDirectory = null)
            : base(Provider.OpenRouter, CreateModelCache(apiKey, cacheDirectory))
        {
            this.apiKey = apiKey;
            this.client = new RestClient(BaseUri, apiKey, httpClient);
            try
            {
                this.InitializeModels(this.RefreshModelsAsync);
            }
            catch
            {
                this.client.Dispose(); throw;
            }
        }

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            this.client.Dispose();
        }

        /// <summary>
        /// Creates a chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Ready to use instance of IChatClient.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            ArgumentNullException.ThrowIfNull(modelInfo);

            // OpenRouter exposes OpenAI responses endpoint for every model, but the reasoning output is broken there.
            // At this point, Anthropic's messages API looks the best option that works for all models. Note, that
            // Anthropic's C# SDK uses "v1/messages" as relative Uri so we can't use default OpenRouter's base uri.
            return new AnthropicMessagesChatClient(BaseUriAnthropicMessages, this.apiKey, modelInfo, Provider.OpenRouter);
        }

        /// <summary>
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync(CancellationToken cancellationToken = default)
        {
            return this.RefreshModelCatalogAsync(this.EnumerateModelsAsync, cancellationToken);
        }

        /// <summary>
        /// Creates a cache scoped to the OpenRouter endpoint and API key that stores raw model response pages.
        /// </summary>
        /// <param name="apiKey">OpenRouter API key used to scope the cache.</param>
        /// <param name="cacheDirectory">Cache directory, or <see langword="null"/> to use the default application data directory.</param>
        /// <returns>A cache that validates persisted pages and converts them into a supported model catalog.</returns>
        internal static ModelCatalogCache CreateModelCache(string apiKey, string? cacheDirectory = null)
        {
            return ModelCatalogCache.Cloud(
                Provider.OpenRouter,
                BaseUri,
                apiKey,
                payload =>
                {
                    string[] responses = payload.GetProperty("responses").Deserialize<string[]>(ModelCatalogCache.JsonOptions)
                                         ?? throw new JsonException("Missing cached OpenRouter responses.");
                    if (responses.Length == 0)
                    {
                        throw new JsonException("Missing OpenRouter model pages.");
                    }

                    List<OpenRouterModel> models = [];
                    for (int i = 0; i < responses.Length; i++)
                    {
                        OpenRouterModelsResponse page =
                            JsonSerializer.Deserialize<OpenRouterModelsResponse>(responses[i], ModelCatalogCache.JsonOptions)
                            ?? throw new JsonException("Missing OpenRouter model page.");
                        ValidatePage(page);
                        if ((i < responses.Length - 1) != !string.IsNullOrWhiteSpace(page.Links?.Next))
                        {
                            throw new JsonException("Incomplete cached OpenRouter pagination.");
                        }

                        models.AddRange(page.Data!);
                    }

                    return ConvertModels(models, CancellationToken.None);
                },
                cacheDirectory);
        }

        /// <summary>
        /// Retrieves all pages of raw OpenRouter model metadata.
        /// </summary>
        /// <param name="cancellationToken">Token used to cancel requests and deserialization.</param>
        /// <param name="responses">Optional list to which each raw JSON response page is appended in API response order.</param>
        /// <returns>A task whose result contains models in API response order, before conversion to <see cref="IModelInfo"/>.</returns>
        internal async Task<List<OpenRouterModel>> GetModelList(CancellationToken cancellationToken = default, List<string>? responses = null)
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

                JsonResponse<OpenRouterModelsResponse> raw = await this.client.SendWithJsonAsync<OpenRouterModelsResponse>(
                    HttpMethod.Get, endpoint, cancellationToken: cancellationToken).ConfigureAwait(false);
                OpenRouterModelsResponse response = raw.Value;
                ValidatePage(response);
                responses?.Add(raw.Json);
                models.AddRange(response.Data!);
                endpoint = response.Links?.Next;
            }

            return models;
        }

        /// <summary>
        /// Retrieves model metadata and builds the supported catalog and its raw response cache payload.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>A task whose result contains converted models and their raw JSON response pages.</returns>
        private async Task<ModelCatalog> EnumerateModelsAsync(CancellationToken cancellationToken)
        {
            List<string> responses = [];
            List<OpenRouterModel> models = await this.GetModelList(cancellationToken, responses).ConfigureAwait(false);
            return new ModelCatalog(
                ConvertModels(models, cancellationToken),
                JsonSerializer.SerializeToElement(new { responses }, ModelCatalogCache.JsonOptions));
        }

        /// <summary>
        /// Removes unsupported model aliases and converts the remaining metadata in source order.
        /// </summary>
        /// <param name="models">Models to convert; unsupported aliases are removed from this list.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Converted models in the remaining source order.</returns>
        private static IReadOnlyList<IModelInfo> ConvertModels(List<OpenRouterModel> models, CancellationToken cancellationToken)
        {
            // Discard model aliases (batch, free and links) without changing the cached response JSON.
            models.RemoveAll(model => model.Id.EndsWith(":batch", StringComparison.Ordinal));
            models.RemoveAll(model => model.Id.EndsWith(":free", StringComparison.Ordinal));
            models.RemoveAll(model => model.Id.StartsWith("~", StringComparison.Ordinal));
            IModelInfo[] supportedModels = new IModelInfo[models.Count];
            for (int i = 0; i < models.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                supportedModels[i] = ConvertModel(models[i]);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return supportedModels;
        }

        /// <summary>
        /// Validates that a response page contains model data with nonempty model identifiers.
        /// </summary>
        /// <param name="response">Model response page to validate.</param>
        /// <exception cref="JsonException">The data array is missing or contains a null model or an empty model identifier.</exception>
        private static void ValidatePage(OpenRouterModelsResponse response)
        {
            if (response.Data is null ||
                response.Data.Any(model => model is null || string.IsNullOrWhiteSpace(model.Id)))
            {
                throw new JsonException("OpenRouter model responses must contain a non-null data array of models with non-empty IDs.");
            }
        }

        /// <summary>
        /// Converts OpenRouter model metadata to model information.
        /// </summary>
        /// <param name="model">OpenRouter metadata for the model to convert.</param>
        /// <returns>Model information containing token limits, features, modalities, and reasoning capabilities.</returns>
        private static ModelInfo ConvertModel(OpenRouterModel model)
        {
            return new ModelInfo(
                model.Id.IndexOf('/') is > 0 and var separator ? model.Id[..separator] : ModelPublishers.Unknown,
                model.Id,
                model.Name,
                model.TopProvider?.MaxCompletionTokens ?? model.ContextLength,
                model.ContextLength,
                model.SupportedParameters?.Contains("tools") == true ? Features.Functions : Features.None,
                ConvertModalities(model.Architecture?.InputModalities),
                ConvertModalities(model.Architecture?.OutputModalities),
                reasoning: ConvertReasoning(model));
        }

        /// <summary>
        /// Maps advertised modality names to modality flags.
        /// </summary>
        /// <param name="modalities">Advertised modality names, or <see langword="null"/> when no modalities are supplied.</param>
        /// <returns>Combined modality flags, with unknown names ignored.</returns>
        private static Modalities ConvertModalities(string[]? modalities)
        {
            Modalities result = 0;
            foreach (string modality in modalities ?? [])
            {
                result |= modality switch
                {
                    "text" => Modalities.Text,
                    "image" => Modalities.Image,
                    "audio" => Modalities.Audio,
                    "video" => Modalities.Video,
                    "pdf" => Modalities.Pdf,
                    "file" => Modalities.File,
                    _ => 0
                };
            }

            return result;
        }

        /// <summary>
        /// Maps advertised reasoning metadata and supported parameters to reasoning capabilities.
        /// </summary>
        /// <param name="model">OpenRouter model metadata containing reasoning support details.</param>
        /// <returns>Reasoning capability flags and standard efforts, or no reasoning support when none is advertised.</returns>
        private static ReasoningCapabilities ConvertReasoning(OpenRouterModel model)
        {
            if (model.Reasoning is null &&
                model.SupportedParameters?.Contains("reasoning") != true &&
                model.SupportedParameters?.Contains("reasoning_effort") != true)
            {
                return ReasoningCapabilities.None;
            }

            return new ReasoningCapabilities
            {
                IsSupported = true,
                CanDisable = model.Reasoning?.Mandatory == false,
                SupportedEfforts = model.Reasoning?.SupportedEfforts?
                    .Select(ParseReasoningEffort)
                    .OfType<ReasoningEffort>()
                    .Distinct()
                    .ToArray(),
                MaxReasoning = model.Reasoning?.SupportedEfforts?.Contains("max") ?? false,
                MinimalReasoning = model.Reasoning?.SupportedEfforts?.Contains("minimal") ?? false
            };
        }

        /// <summary>
        /// Maps an OpenRouter reasoning effort name to a standard reasoning effort.
        /// </summary>
        /// <param name="effort">Advertised reasoning effort name.</param>
        /// <returns>The corresponding standard effort, or <see langword="null"/> for an unknown or missing name.</returns>
        private static ReasoningEffort? ParseReasoningEffort(string? effort)
        {
            return effort switch
            {
                "none" => ReasoningEffort.None,
                "minimal" or "low" => ReasoningEffort.Low,
                "medium" => ReasoningEffort.Medium,
                "high" => ReasoningEffort.High,
                "xhigh" or "max" => ReasoningEffort.ExtraHigh,
                _ => null
            };
        }
    }
}
