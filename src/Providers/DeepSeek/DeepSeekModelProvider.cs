using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Clients.OpenAI.Completions;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.DeepSeek;

/// <summary>
/// DeepSeek provider with cloud model discovery and OpenAI-compatible completions.
/// </summary>
internal class DeepSeekModelProvider : ModelProvider, IModelProvider
{
    private const string ModelsEndpoint = "models";

    public const string ApiKeyEnvVar = "DEEPSEEK_API_KEY";
    private static readonly Uri BaseUri = new("https://api.deepseek.com/");
    private readonly string apiKey;
    private readonly RestClient client;

    /// <summary>
    /// Initializes a provider using the DeepSeek API key from the environment.
    /// </summary>
    public DeepSeekModelProvider()
        : this(SystemUtil.GetEnvironmentVariableValue(ApiKeyEnvVar), null)
    {
    }

    /// <summary>
    /// Initializes a DeepSeek provider with the specified API key.
    /// </summary>
    public DeepSeekModelProvider(string apiKey)
        : this(apiKey, null)
    {
    }

    /// <summary>
    /// Initializes a provider with an optional HTTP transport.
    /// </summary>
    /// <remarks>The caller retains ownership of a supplied HTTP client.</remarks>
    internal DeepSeekModelProvider(string? apiKey, HttpClient? httpClient)
        : base(Provider.DeepSeek)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("Missing DeepSeek API key.");
        }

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
        return models;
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
    /// Retrieves and converts model metadata.
    /// </summary>
    private async Task<IReadOnlyList<IModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        DeepSeekModelsResponse response = await this.client.SendAsync<DeepSeekModelsResponse>(
            HttpMethod.Get, ModelsEndpoint, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ConvertModels(response, cancellationToken);
    }
}