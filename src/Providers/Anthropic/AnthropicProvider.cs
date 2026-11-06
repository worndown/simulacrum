using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Models;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Utilities;
using AnthropicModelInfo = Anthropic.Models.Models.ModelInfo;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Anthropic provider.
    /// </summary>
    internal class AnthropicProvider : AIProvider, IAIProvider
    {
        private static readonly Uri BaseUri = new("https://api.anthropic.com/");
        private readonly string apiKey;
        private readonly AnthropicClient client;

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

        /// <summary>
        /// Initializes an Anthropic provider with the specified model cache directory.
        /// </summary>
        /// <param name="apiKey">Anthropic API key.</param>
        /// <param name="cacheDirectory">Cache directory, or <see langword="null"/> to use the default application data directory.</param>
        internal AnthropicProvider(string? apiKey, string? cacheDirectory)
            : this(apiKey, cacheDirectory, null)
        {
        }

        /// <summary>
        /// Initializes an Anthropic provider with an optional SDK client and model cache directory.
        /// </summary>
        /// <param name="apiKey">Anthropic API key.</param>
        /// <param name="cacheDirectory">Cache directory, or <see langword="null"/> to use the default application data directory.</param>
        /// <param name="client">SDK client to use, or <see langword="null"/> to create one.</param>
        /// <remarks>The provider owns the SDK client and disposes it on initialization failure or provider disposal.</remarks>
        internal AnthropicProvider(string? apiKey, string? cacheDirectory, AnthropicClient? client)
            : base(Provider.Anthropic, CreateModelCache(apiKey, cacheDirectory, client?.BaseUrl))
        {
            this.apiKey = apiKey!;
            this.client = client ?? new AnthropicClient
            {
                ApiKey = this.apiKey,
                BaseUrl = ResolveEndpoint(null).AbsoluteUri,
                MaxRetries = 3
            };
            try
            {
                this.InitializeModels(this.RefreshModelsAsync);
            }
            catch
            {
                this.client.Dispose();
                throw;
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
        /// Refreshes list of models asynchronously.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>Task representing async operation.</returns>
        public Task RefreshModelsAsync(CancellationToken cancellationToken = default)
        {
            return this.RefreshModelCatalogAsync(this.EnumerateModelsAsync, cancellationToken);
        }

        /// <summary>
        /// Gets chat client for the specified model.
        /// </summary>
        /// <param name="modelInfo">Model information.</param>
        /// <returns>Chat client instance.</returns>
        public IChatClient GetChatClient(IModelInfo modelInfo)
        {
            this.EnsureModelProvider(modelInfo);
            return new AnthropicMessagesChatClient(new Uri(this.client.BaseUrl), this.apiKey, modelInfo);
        }

        /// <summary>
        /// Creates a cache scoped to the endpoint and API key that stores and converts SDK model metadata.
        /// </summary>
        /// <param name="apiKey">Anthropic API key used to scope the cache.</param>
        /// <param name="cacheDirectory">Cache directory, or <see langword="null"/> to use the default application data directory.</param>
        /// <param name="baseUrl">Endpoint URL, or <see langword="null"/> to resolve the configured or default endpoint.</param>
        /// <returns>A cache that restores supported models from persisted SDK metadata.</returns>
        internal static ModelCatalogCache CreateModelCache(string? apiKey, string? cacheDirectory = null, string? baseUrl = null)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("Missing Anthropic API key.");
            }

            return ModelCatalogCache.Cloud(Provider.Anthropic, ResolveEndpoint(baseUrl), apiKey, payload =>
            {
                try
                {
                    AnthropicModelInfo[] models = payload.Deserialize<AnthropicModelInfo[]>(ModelCatalogCache.JsonOptions)
                        ?? throw new JsonException("Missing cached Anthropic models.");
                    return ConvertModels(models, CancellationToken.None);
                }
                catch (Exception ex) when (ex is AnthropicInvalidDataException or OverflowException)
                {
                    throw new JsonException("Invalid cached Anthropic model metadata.", ex);
                }
            }, cacheDirectory);
        }

        /// <summary>
        /// Resolves and normalizes the Anthropic endpoint URL.
        /// </summary>
        /// <param name="baseUrl">Explicit endpoint URL, or <see langword="null"/> to use <c>ANTHROPIC_BASE_URL</c> or the default API endpoint.</param>
        /// <returns>The resolved endpoint URI with a trailing slash.</returns>
        private static Uri ResolveEndpoint(string? baseUrl)
        {
            return ModelCatalogCache.NormalizeEndpoint(new Uri(
                baseUrl ?? Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL") ?? BaseUri.AbsoluteUri));
        }

        /// <summary>
        /// Retrieves SDK model metadata and builds the supported catalog and its cache payload.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>A task whose result contains the converted models and serialized SDK metadata.</returns>
        private async Task<ModelCatalog> EnumerateModelsAsync(CancellationToken cancellationToken)
        {
            List<AnthropicModelInfo> models = await this.GetModelListAsync(cancellationToken).ConfigureAwait(false);
            return new ModelCatalog(
                ConvertModels(models, cancellationToken),
                JsonSerializer.SerializeToElement(models, ModelCatalogCache.JsonOptions));
        }

        /// <summary>
        /// Retrieves every page of the active model catalog through the Anthropic SDK.
        /// </summary>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>A task whose result contains SDK model metadata in API response order.</returns>
        private async Task<List<AnthropicModelInfo>> GetModelListAsync(CancellationToken cancellationToken)
        {
            List<AnthropicModelInfo> models = [];
            ModelListPage page = await this.client.Models.List(new ModelListParams
            {
                Lifecycle = [Lifecycle.Active],
                Limit = 1000
            }, cancellationToken).ConfigureAwait(false);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                models.AddRange(page.Items);
                if (!page.HasNext())
                {
                    break;
                }

                page = await page.Next(cancellationToken).ConfigureAwait(false);
            }

            return models;
        }

        /// <summary>
        /// Filters SDK metadata and converts supported models in source order.
        /// </summary>
        /// <param name="sources">SDK model metadata to filter and convert.</param>
        /// <param name="cancellationToken">The token to monitor for cancellation.</param>
        /// <returns>A read-only catalog of active models compatible with adaptive thinking, including known models with missing capabilities.</returns>
        private static IReadOnlyList<IModelInfo> ConvertModels(IEnumerable<AnthropicModelInfo> sources, CancellationToken cancellationToken)
        {
            List<IModelInfo> models = [];
            foreach (AnthropicModelInfo source in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (source is null) throw new JsonException("Anthropic model lists must not contain null entries.");
                if (source.Lifecycle != ModelInfoLifecycle.Active) continue;
                if (source.Capabilities is { } capabilities &&
                    (!capabilities.Thinking.Supported || !capabilities.Thinking.Types.Adaptive.Supported)) continue;

                if (ConvertModelInfo(source) is { } model) models.Add(model);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return models.AsReadOnly();
        }

        /// <summary>
        /// Converts SDK model metadata, using an exact registry match to fill missing capabilities or token limits.
        /// </summary>
        /// <param name="source">SDK metadata for the model to convert.</param>
        /// <returns>Validated model information, or <see langword="null"/> when the metadata and registry cannot supply the required information.</returns>
        internal static ModelInfo? ConvertModelInfo(AnthropicModelInfo source)
        {
            ArgumentNullException.ThrowIfNull(source);
            IModelInfo? registered = ModelRegistry.Anthropic.AllModels.FirstOrDefault(model =>
                string.Equals(model.Id, source.ID, StringComparison.Ordinal));
            ModelCapabilities? capabilities = source.Capabilities;
            long? contextLength = source.MaxInputTokens ?? registered?.ContextLength;
            long? maxOutputTokens = source.MaxTokens ?? registered?.MaxTokens;
            if (contextLength is null || maxOutputTokens is null || capabilities is null && registered is null)
            {
                return null;
            }

            Modalities inputModalities = capabilities is null ? registered!.InputModality : Modalities.Text;
            if (capabilities?.PdfInput.Supported == true) inputModalities |= Modalities.Pdf;
            if (capabilities?.ImageInput.Supported == true) inputModalities |= Modalities.Image;
            ReasoningCapabilities reasoning = capabilities is null ? registered!.Reasoning : ConvertReasoning(capabilities);

            ModelInfo model = new(
                Provider.Anthropic,
                source.ID,
                source.DisplayName,
                checked((int)maxOutputTokens.Value),
                checked((int)contextLength.Value),
                Features.Functions,
                inputModalities,
                Modalities.Text,
                reasoning: reasoning);
            ReasoningValidation.ValidateModel(model);
            return model;
        }

        /// <summary>
        /// Maps SDK thinking and effort support to reasoning capabilities.
        /// </summary>
        /// <param name="capabilities">SDK capabilities advertised by the model.</param>
        /// <returns>Reasoning capabilities with confirmed effort controls, or no reasoning support when thinking is unsupported.</returns>
        private static ReasoningCapabilities ConvertReasoning(ModelCapabilities capabilities)
        {
            if (!capabilities.Thinking.Supported)
            {
                return ReasoningCapabilities.None;
            }

            bool canDisableReasoning = capabilities.Thinking.Types.Disabled.Supported;
            bool maxEffort = false;
            List<ReasoningEffort> supportedEfforts = [];
            if (capabilities.Effort is { Supported: true } effort)
            {
                if (effort.Low.Supported) supportedEfforts.Add(ReasoningEffort.Low);
                if (effort.Medium.Supported) supportedEfforts.Add(ReasoningEffort.Medium);
                if (effort.High.Supported) supportedEfforts.Add(ReasoningEffort.High);
                if (effort.Xhigh?.Supported ?? false) supportedEfforts.Add(ReasoningEffort.ExtraHigh);
                if (effort.Max.Supported) maxEffort = true;
            }

            // Null permits provider defaults without advertising unsupported effort controls.
            ReasoningEffort[]? efforts = null;
            if (supportedEfforts.Count > 0)
            {
                if (canDisableReasoning) supportedEfforts.Insert(0, ReasoningEffort.None);
                efforts = [.. supportedEfforts];
            }

            return new ReasoningCapabilities
            {
                IsSupported = true,
                CanDisable = canDisableReasoning,
                MaxReasoning = maxEffort,
                SupportedEfforts = efforts
            };
        }
    }
}
