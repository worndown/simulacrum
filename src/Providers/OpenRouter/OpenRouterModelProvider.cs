using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.Anthropic.Messages;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.OpenRouter;

/// <summary>
/// OpenRouter provider with cloud model discovery.
/// </summary>
internal class OpenRouterModelProvider : ModelProvider, IModelProvider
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
    public OpenRouterModelProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar) ?? throw new ArgumentException("Missing OpenRouter API key."))
    {
    }

    /// <summary>
    /// Initializes an OpenRouter provider with the specified API key.
    /// </summary>
    /// <param name="apiKey">OpenRouter API key.</param>
    public OpenRouterModelProvider(string apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes an OpenRouter provider with an optional HTTP client.
    /// </summary>
    /// <param name="apiKey">OpenRouter API key.</param>
    /// <param name="httpClient">HTTP client to use, or null to create one.</param>
    /// <remarks>The caller retains ownership of a supplied HTTP client.</remarks>
    public OpenRouterModelProvider(string apiKey, HttpClient? httpClient)
        : base(Provider.OpenRouter)
    {
        this.apiKey = apiKey;
        this.client = new RestClient(BaseUri, apiKey, httpClient);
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
    /// Retrieves all pages of raw OpenRouter model metadata.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel requests and deserialization.</param>
    /// <returns>A task whose result contains models in API response order, before conversion to IModelInfo.</returns>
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
            ValidatePage(response);
            models.AddRange(response.Data!);
            endpoint = response.Links?.Next;
        }

        return models;
    }

    /// <summary>
    /// Validates that a response page contains model data with nonempty model identifiers.
    /// </summary>
    /// <param name="response">Model response page to validate.</param>
    private static void ValidatePage(OpenRouterModelsResponse response)
    {
        if (response.Data is null || response.Data.Any(model => model is null || string.IsNullOrWhiteSpace(model.Id)))
        {
            throw new JsonException("OpenRouter model responses must contain models with non-empty IDs.");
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
    /// <param name="modalities">Advertised modality names, or null when no modalities are supplied.</param>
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

    /// <summary>
    /// Retrieves and converts model metadata.
    /// </summary>
    private async Task<IReadOnlyList<IModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        List<OpenRouterModel> models = await this.GetModelList(cancellationToken).ConfigureAwait(false);
        List<IModelInfo> supported = [];
        foreach (OpenRouterModel model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (model.Id.EndsWith(":batch", StringComparison.Ordinal) ||
                model.Id.EndsWith(":free", StringComparison.Ordinal) ||
                model.Id.StartsWith("~", StringComparison.Ordinal))
            {
                continue;
            }

            supported.Add(ConvertModel(model));
        }

        return supported;
    }
}