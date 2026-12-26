using System.Text.Json;
using Anthropic;
using Anthropic.Models.Models;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;
using AnthropicModelInfo = Anthropic.Models.Models.ModelInfo;
using ModelInfo = Simulacrum.AI.Core.ModelInfo;

namespace Simulacrum.AI.Providers.Anthropic;

/// <summary>
/// Anthropic provider.
/// </summary>
internal class AnthropicModelProvider : ModelProvider, IModelProvider
{
    public const string ApiKeyEnvVar = "ANTHROPIC_API_KEY";
    private static readonly Uri BaseUri = new("https://api.anthropic.com/");
    private readonly string apiKey;
    private readonly AnthropicClient client;

    /// <summary>
    /// Initializes a new instance of the AnthropicModelProvider class.
    /// </summary>
    public AnthropicModelProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar))
    {
    }

    /// <summary>
    /// Initializes a new instance of the AnthropicModelProvider class.
    /// </summary>
    /// <param name="apiKey">API key.</param>
    public AnthropicModelProvider(string? apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes an Anthropic provider with an optional SDK client.
    /// </summary>
    /// <param name="apiKey">Anthropic API key.</param>
    /// <param name="client">SDK client to use, or null to create one.</param>
    /// <remarks>The provider owns the SDK client and disposes it on provider disposal.</remarks>
    internal AnthropicModelProvider(string? apiKey, AnthropicClient? client)
        : base(Provider.Anthropic)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new ArgumentException("Missing Anthropic API key.");
        }

        this.apiKey = apiKey;
        this.client = client ?? new AnthropicClient
        {
            ApiKey = this.apiKey,
            BaseUrl = BaseUri.AbsoluteUri,
            MaxRetries = 3
        };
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
        EnsureModelPublisher(modelInfo, ModelPublishers.Anthropic);
        return new AnthropicMessagesChatClient(new Uri(this.client.BaseUrl), this.apiKey, modelInfo, Provider.Anthropic);
    }

    /// <summary>
    /// Converts SDK model metadata, using an exact registry match to fill missing capabilities or token limits.
    /// </summary>
    /// <param name="source">SDK metadata for the model to convert.</param>
    /// <returns>Validated model information, or null when the metadata and registry cannot supply the required information.</returns>
    internal static ModelInfo? ConvertModelInfo(AnthropicModelInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        IModelInfo? registered = ModelRegistry.Anthropic.AllModels.FirstOrDefault(model =>
            string.Equals(model.Id, source.ID, StringComparison.Ordinal));
        ModelCapabilities? capabilities = source.Capabilities;
        long? contextLength = source.MaxInputTokens ?? registered?.ContextLength;
        long? maxOutputTokens = source.MaxTokens ?? registered?.MaxTokens;
        if (contextLength is null || maxOutputTokens is null || (capabilities is null && registered is null))
        {
            return null;
        }

        Modalities inputModalities = capabilities is null ? registered!.InputModality : Modalities.Text;
        if (capabilities?.PdfInput.Supported == true)
        {
            inputModalities |= Modalities.Pdf;
        }

        if (capabilities?.ImageInput.Supported == true)
        {
            inputModalities |= Modalities.Image;
        }

        ReasoningCapabilities reasoning = capabilities is null ? registered!.Reasoning : ConvertReasoning(capabilities);

        ModelInfo model = new(
            ModelPublishers.Anthropic,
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
            if (effort.Low.Supported)
            {
                supportedEfforts.Add(ReasoningEffort.Low);
            }

            if (effort.Medium.Supported)
            {
                supportedEfforts.Add(ReasoningEffort.Medium);
            }

            if (effort.High.Supported)
            {
                supportedEfforts.Add(ReasoningEffort.High);
            }

            if (effort.Xhigh?.Supported ?? false)
            {
                supportedEfforts.Add(ReasoningEffort.ExtraHigh);
            }

            if (effort.Max.Supported)
            {
                maxEffort = true;
            }
        }

        // Null permits provider defaults without advertising unsupported effort controls.
        ReasoningEffort[]? efforts = null;
        if (supportedEfforts.Count > 0)
        {
            if (canDisableReasoning)
            {
                supportedEfforts.Insert(0, ReasoningEffort.None);
            }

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

    /// <summary>
    /// Converts each page of active models in API response order.
    /// </summary>
    private async Task<IReadOnlyList<IModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        List<IModelInfo> models = [];
        ModelListPage page = await this.client.Models.List(new ModelListParams
        {
            Lifecycle = [Lifecycle.Active],
            Limit = 1000
        }, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (AnthropicModelInfo source in page.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (source is null)
                {
                    throw new JsonException("Anthropic model lists must not contain null entries.");
                }

                if (source.Lifecycle != ModelInfoLifecycle.Active)
                {
                    continue;
                }

                if (source.Capabilities is { } capabilities &&
                    (!capabilities.Thinking.Supported || !capabilities.Thinking.Types.Adaptive.Supported))
                {
                    continue;
                }

                if (ConvertModelInfo(source) is { } model)
                {
                    models.Add(model);
                }
            }

            if (!page.HasNext())
            {
                break;
            }

            page = await page.Next(cancellationToken).ConfigureAwait(false);
        }

        return models;
    }
}