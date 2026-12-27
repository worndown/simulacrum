using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.OpenRouter;

/// <summary>
/// OpenRouter provider with cloud model discovery.
/// </summary>
internal class OpenRouterModelProvider : CloudModelProvider, IModelProvider
{
    private const string ModelsEndpoint = "models";
    public const string ApiKeyEnvVar = "OPENROUTER_API_KEY";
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
        : this(new CloudProviderOptions { ApiKey = apiKey }, httpClient)
    {
    }

    /// <summary>
    /// Initializes a provider with cloud connection and catalog configuration.
    /// </summary>
    internal OpenRouterModelProvider(CloudProviderOptions options, HttpClient? httpClient = null)
        : base(Provider.OpenRouter, options, httpClient)
    {
        this.client = new RestClient(this.Endpoint, this.ApiKey, httpClient);
    }

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.client.Dispose();
    }

    /// <summary>
    /// Retrieves all pages of raw OpenRouter model metadata.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel requests and deserialization.</param>
    /// <returns>A task whose result contains models in API response order, before conversion to ModelInfo.</returns>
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
        return new ModelInfo(model.Id)
        {
            Publisher = model.Id.IndexOf('/') is > 0 and var separator ? model.Id[..separator] : null,
            Name = string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name,
            MaxOutputTokens = model.TopProvider?.MaxCompletionTokens,
            ContextLength = model.ContextLength,
            InputModality = ConvertModalities(model.Architecture?.InputModalities),
            OutputModality = ConvertModalities(model.Architecture?.OutputModalities),
            Reasoning = ConvertReasoning(model),
            Capabilities = new ModelCapabilities
            {
                Chat = model.Endpoints?.Any(endpoint => ParseChatProtocol(endpoint) is not null),
                Embeddings = model.Endpoints?.Contains("/api/v1/embeddings", StringComparer.Ordinal),
                Reranking = model.Endpoints?.Contains("/api/v1/rerank", StringComparer.Ordinal),
                Functions = model.SupportedParameters?.Contains("tools", StringComparer.Ordinal)
            },
            SupportedChatProtocols = model.Endpoints?.Select(ParseChatProtocol).OfType<ChatProtocol>().Distinct().ToArray(),
            Properties = model.Endpoints is { } endpoints
                ? new Dictionary<string, object> { ["endpoints"] = endpoints } : null
        };
    }

    /// <summary>
    /// Maps advertised modality names to modality flags.
    /// </summary>
    /// <param name="modalities">Advertised modality names, or null when no modalities are supplied.</param>
    /// <returns>Combined modality flags, with unknown names ignored.</returns>
    private static Modalities? ConvertModalities(string[]? modalities)
    {
        if (modalities is null)
        {
            return null;
        }
        Modalities result = 0;
        foreach (string modality in modalities)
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
            return model.SupportedParameters is null ? new ReasoningCapabilities() : ReasoningCapabilities.None;
        }

        return new ReasoningCapabilities
        {
            IsSupported = true,
            CanDisable = model.Reasoning?.Mandatory is { } mandatory ? !mandatory : null,
            SupportedEfforts = model.Reasoning?.SupportedEfforts?
                .Select(ParseReasoningEffort)
                .OfType<ReasoningEffort>()
                .Distinct()
                .ToArray(),
            MaxReasoning = model.Reasoning?.SupportedEfforts?.Contains("max"),
            MinimalReasoning = model.Reasoning?.SupportedEfforts?.Contains("minimal")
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
            "low" => ReasoningEffort.Low,
            "medium" => ReasoningEffort.Medium,
            "high" => ReasoningEffort.High,
            "xhigh" => ReasoningEffort.ExtraHigh,
            _ => null
        };
    }

    /// <summary>
    /// Retrieves and converts model metadata.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        List<OpenRouterModel> models = await this.GetModelList(cancellationToken).ConfigureAwait(false);
        List<ModelInfo> supported = [];
        foreach (OpenRouterModel model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            supported.Add(ConvertModel(model));
        }

        return supported;
    }

    /// <summary>
    /// Maps advertised chat endpoints independently of other operations.
    /// </summary>
    private static ChatProtocol? ParseChatProtocol(string? endpoint) => endpoint switch
    {
        "/api/v1/chat/completions" => ChatProtocol.ChatCompletions,
        "/api/v1/responses" => ChatProtocol.Responses,
        "/api/v1/messages" => ChatProtocol.Messages,
        _ => null
    };
}
