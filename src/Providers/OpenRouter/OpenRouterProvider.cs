using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Responses;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Providers
{
    internal class OpenRouterProvider : AIProvider, IAIProvider
    {
        private const string ModelsEndpoint = "models";
        public const string ApiKeyEnvVar = "OPENROUTER_API_KEY";
        private static readonly Uri BaseUri = new("https://openrouter.ai/api/v1/");
        private readonly string apiKey;
        private readonly RestClient client;

        /// <summary>
        /// Initializes a provider using the OpenRouter API key from the environment.
        /// </summary>
        public OpenRouterProvider()
            : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar) ?? throw new ArgumentException("Missing OpenRouter API key."))
        {
        }

        public OpenRouterProvider(string apiKey) 
            : this(apiKey, null)
        {
        }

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
            this.EnsureModelProvider(modelInfo);

            // If we ever decide to use Anthropic messages API here we will have to pass "https://openrouter.ai/api/"
            // as endpoint to `AnthropicMessagesChatClient`. Anthropic C# SDK uses "v1/messages" as relative Uri.
            return new OpenAIResponsesChatClient(BaseUri, this.apiKey, modelInfo);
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
        /// <param name="responses">Received raw output JSON response.</param>
        /// <returns>Models in API response order, before conversion to IModelInfo.</returns>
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

        private async Task<ModelCatalog> EnumerateModelsAsync(CancellationToken cancellationToken)
        {
            List<string> responses = [];
            List<OpenRouterModel> models = await this.GetModelList(cancellationToken, responses).ConfigureAwait(false);
            return new ModelCatalog(
                ConvertModels(models, cancellationToken),
                JsonSerializer.SerializeToElement(new { responses }, ModelCatalogCache.JsonOptions));
        }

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

        private static void ValidatePage(OpenRouterModelsResponse response)
        {
            if (response.Data is null ||
                response.Data.Any(model => model is null || string.IsNullOrWhiteSpace(model.Id)))
            {
                throw new JsonException("OpenRouter model responses must contain a non-null data array of models with non-empty IDs.");
            }
        }

        private static ModelInfo ConvertModel(OpenRouterModel model)
        {
            // TODO: model info should contain which API model supports so we can create correct client
            return new ModelInfo(
                Provider.OpenRouter,
                model.Id,
                model.Name,
                model.TopProvider?.MaxCompletionTokens ?? model.ContextLength,
                model.ContextLength,
                model.SupportedParameters?.Contains("tools") == true ? Features.Functions : Features.None,
                ConvertModalities(model.Architecture?.InputModalities),
                ConvertModalities(model.Architecture?.OutputModalities),
                reasoning: ConvertReasoning(model),
                pricing: ConvertPricing(model.Pricing))
            {
                Tokenizer = model.Architecture?.Tokenizer ?? string.Empty
            };
        }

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

        private static Pricing? ConvertPricing(OpenRouterPricing? pricing)
        {
            return pricing is null ? null : new Pricing
            {
                Input = ParsePrice(pricing.Prompt),
                Output = ParsePrice(pricing.Completion),
                InputCacheRead = ParsePrice(pricing.InputCacheRead),
                InputCacheWrite = ParsePrice(pricing.InputCacheWrite),
                WebSearch = ParsePrice(pricing.WebSearch, scale: 1)
            };
        }

        private static float? ParsePrice(string? value, double scale = 1_000_000)
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double price))
            {
                return null;
            }

            float result = (float)(price * scale);
            return float.IsFinite(result) ? result : null;
        }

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
