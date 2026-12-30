using System.Text.Json;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;
using Simulacrum.AI.Core.Utilities;

namespace Simulacrum.AI.Providers.DeepSeek;

/// <summary>
/// DeepSeek provider with cloud model discovery and OpenAI-compatible completions.
/// </summary>
internal class DeepSeekModelProvider : CloudModelProvider, IModelProvider
{
    private const string ModelsEndpoint = "models";

    public const string ApiKeyEnvVar = "DEEPSEEK_API_KEY";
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
        : this(
            new CloudProviderOptions
            {
                ApiKey = apiKey ?? throw new ArgumentException("Missing DeepSeek API key.")
            }, httpClient)
    {
    }

    /// <summary>
    /// Initializes a provider with cloud connection and catalog configuration.
    /// </summary>
    internal DeepSeekModelProvider(CloudProviderOptions options, HttpClient? httpClient = null)
        : base(Provider.DeepSeek, options, httpClient)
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
    /// Validates model metadata and converts it to model information in response order.
    /// </summary>
    private static IReadOnlyList<ModelInfo> ConvertModels(DeepSeekModelsResponse response, CancellationToken cancellationToken)
    {
        if (response.Data is null)
        {
            throw new JsonException("DeepSeek model responses must contain a non-null data array.");
        }

        ModelInfo[] models = new ModelInfo[response.Data.Length];
        for (int i = 0; i < response.Data.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DeepSeekModel? source = response.Data[i];
            if (source is null || string.IsNullOrWhiteSpace(source.Id) ||
                source.MaxOutputTokens is <= 0 || source.ContextWindow is <= 0)
            {
                throw new JsonException("DeepSeek models must have non-empty IDs and positive token limits when supplied.");
            }

            models[i] = ReasoningValidation.ValidateModel(new ModelInfo(source.Id)
            {
                Publisher = ModelPublishers.DeepSeek,
                Name = string.IsNullOrWhiteSpace(source.Name) ? source.Id : source.Name,
                MaxOutputTokens = source.MaxOutputTokens,
                ContextLength = source.ContextWindow,
                InputModality = ConvertModalities(source.InputModalities),
                OutputModality = ConvertModalities(source.OutputModalities),
                Reasoning = ConvertReasoning(source.Effort),
                Capabilities = new ModelCapabilities { Chat = true, Functions = true },
                SupportedChatProtocols = [ChatProtocol.ChatCompletions],
                Properties = source.ApiCapabilities is { ValueKind: not JsonValueKind.Null } capabilities
                    ? new Dictionary<string, object> { ["api_capabilities"] = capabilities }
                    : null
            });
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
    /// Maps advertised effort levels without inferring model-specific reasoning controls.
    /// </summary>
    private static ReasoningCapabilities ConvertReasoning(DeepSeekEffort? effort)
    {
        if (effort is null)
        {
            return new ReasoningCapabilities();
        }

        List<ReasoningEffort> supported = [ReasoningEffort.None];
        bool? minimal = effort.SupportedLevels is null ? null : false;
        bool? max = effort.SupportedLevels is null ? null : false;
        foreach (string level in effort.SupportedLevels ?? [])
        {
            if (level == "minimal")
            {
                minimal = true;
            }
            if (level == "max")
            {
                max = true;
            }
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
            SupportedEfforts = effort.SupportedLevels is null ? null : supported.ToArray()
        };
    }

    /// <summary>
    /// Retrieves and converts model metadata.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        DeepSeekModelsResponse response = await this.client.SendAsync<DeepSeekModelsResponse>(
            HttpMethod.Get, ModelsEndpoint, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ConvertModels(response, cancellationToken);
    }
}
