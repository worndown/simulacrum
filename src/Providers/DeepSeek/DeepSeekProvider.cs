using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.DeepSeek;

/// <summary>
/// DeepSeek provider with cloud model discovery and OpenAI-compatible completions.
/// </summary>
internal class DeepSeekProvider : AIProvider, IAIProvider
{
    private const string ModelsEndpoint = "models";

    public const string ApiKeyEnvVar = "DEEPSEEK_API_KEY";
    private static readonly Uri BaseUri = new("https://api.deepseek.com/");
    private readonly string apiKey;
    private readonly RestClient client;

    /// <summary>
    /// Initializes a provider using the DeepSeek API key from the environment.
    /// </summary>
    public DeepSeekProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar), null)
    {
    }

    /// <summary>
    /// Initializes a DeepSeek provider with the specified API key.
    /// </summary>
    public DeepSeekProvider(string apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes a provider with optional model cache storage and HTTP transport.
    /// </summary>
    /// <remarks>The caller retains ownership of a supplied HTTP client.</remarks>
    internal DeepSeekProvider(string? apiKey, string? cacheDirectory, HttpClient? httpClient = null)
        : base(Provider.DeepSeek, CreateModelCache(apiKey, cacheDirectory))
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Missing DeepSeek API key.");
        }

        this.apiKey = apiKey;
        this.client = new RestClient(BaseUri, apiKey, httpClient);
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
        EnsureModelPublisher(modelInfo, ModelPublishers.DeepSeek);

        // TODO: DeepSeek supports responses API now, but there's some issues with thinking
        return new OpenAICompletionsChatClient(BaseUri, this.apiKey, modelInfo, Provider.DeepSeek);
    }

    /// <summary>
    /// Creates a credential-scoped cache of the original model response JSON.
    /// </summary>
    internal static ModelCatalogCache CreateModelCache(string? apiKey, string? cacheDirectory = null)
    {
        return ModelCatalogCache.Cloud(Provider.DeepSeek, BaseUri, apiKey, payload =>
        {
            string[] responses = payload.GetProperty("responses").Deserialize<string[]>(ModelCatalogCache.JsonOptions)
                                 ?? throw new JsonException("Missing cached DeepSeek response.");
            if (responses.Length != 1 || string.IsNullOrWhiteSpace(responses[0]))
            {
                throw new JsonException("The DeepSeek model cache must contain exactly one response.");
            }

            DeepSeekModelsResponse response = JsonSerializer.Deserialize<DeepSeekModelsResponse>(
                                                  responses[0], ModelCatalogCache.JsonOptions)
                                              ?? throw new JsonException("Missing cached DeepSeek model list.");
            return ConvertModels(response, CancellationToken.None);
        }, cacheDirectory);
    }

    /// <summary>
    /// Validates model metadata and converts it to model information in response order.
    /// </summary>
    private static IReadOnlyList<IModelInfo> ConvertModels(DeepSeekModelsResponse response, CancellationToken cancellationToken)
    {
        if (response.Data is null)
        {
            throw new JsonException("DeepSeek model responses must contain a non-null data array.");
        }

        IModelInfo[] models = new IModelInfo[response.Data.Length];
        for (int i = 0; i < response.Data.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DeepSeekModel? source = response.Data[i];
            if (source is null || string.IsNullOrWhiteSpace(source.Id) ||
                source.MaxOutputTokens is not > 0 || source.ContextWindow is not > 0)
            {
                throw new JsonException("DeepSeek models must have non-empty IDs and positive output and context token limits.");
            }

            models[i] = ReasoningValidation.ValidateModel(new ModelInfo(
                ModelPublishers.DeepSeek,
                source.Id,
                string.IsNullOrWhiteSpace(source.Name) ? source.Id : source.Name,
                source.MaxOutputTokens.Value,
                source.ContextWindow.Value,
                Features.Functions,
                ConvertModalities(source.InputModalities),
                ConvertModalities(source.OutputModalities),
                reasoning: ConvertReasoning(source.Effort)));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Array.AsReadOnly(models);
    }

    /// <summary>
    /// Maps advertised modality names to flags, defaulting to text when metadata is absent.
    /// </summary>
    private static Modalities ConvertModalities(string[]? modalities)
    {
        if (modalities is null)
        {
            return Modalities.Text;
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
    /// Maps advertised effort levels to reasoning capabilities, using DeepSeek defaults when metadata is absent.
    /// </summary>
    private static ReasoningCapabilities ConvertReasoning(DeepSeekEffort? effort)
    {
        if (effort is null)
        {
            return ReasoningCapabilities.DeepSeek4;
        }

        List<ReasoningEffort> supported = [ReasoningEffort.None];
        bool minimal = false;
        bool max = false;
        foreach (string level in effort.SupportedLevels ?? [])
        {
            minimal |= level == "minimal";
            max |= level == "max";
            ReasoningEffort? standard = level switch
            {
                "low" => ReasoningEffort.Low,
                "medium" => ReasoningEffort.Medium,
                "high" => ReasoningEffort.High,
                "xhigh" => ReasoningEffort.ExtraHigh,
                _ => null
            };

            if (standard is { } value && !supported.Contains(value))
            {
                supported.Add(value);
            }
        }

        return new ReasoningCapabilities
        {
            IsSupported = true,
            CanDisable = true,
            MinimalReasoning = minimal,
            MaxReasoning = max,
            SupportedEfforts = supported.Count > 1 || minimal || max ? supported.ToArray() : null
        };
    }

    /// <summary>
    /// Retrieves model metadata and builds the catalog and its raw response cache payload.
    /// </summary>
    private async Task<ModelCatalog> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        JsonResponse<DeepSeekModelsResponse> response = await this.client.SendWithJsonAsync<DeepSeekModelsResponse>(
            HttpMethod.Get, ModelsEndpoint, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new ModelCatalog(
            ConvertModels(response.Value, cancellationToken),
            JsonSerializer.SerializeToElement(new { responses = new[] { response.Json } }, ModelCatalogCache.JsonOptions));
    }
}