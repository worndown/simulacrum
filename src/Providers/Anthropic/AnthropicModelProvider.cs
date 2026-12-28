using System.Text.Json;
using Anthropic;
using Anthropic.Core;
using Anthropic.Models.Models;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Utilities;
using AnthropicModelInfo = Anthropic.Models.Models.ModelInfo;

namespace Simulacrum.AI.Providers.Anthropic;

/// <summary>
/// Anthropic provider.
/// </summary>
internal class AnthropicModelProvider : CloudModelProvider, IModelProvider
{
    public const string ApiKeyEnvVar = "ANTHROPIC_API_KEY";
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
        : base(Provider.Anthropic, new CloudProviderOptions { ApiKey = apiKey ?? throw new ArgumentException("Missing Anthropic API key.") })
    {
        this.client = client ?? this.CreateDiscoveryClient();
    }

    /// <summary>
    /// Initializes a provider with cloud connection and catalog configuration.
    /// </summary>
    internal AnthropicModelProvider(CloudProviderOptions options, HttpClient? httpClient = null)
        : base(Provider.Anthropic, options, httpClient)
    {
        this.client = this.CreateDiscoveryClient();
    }

    private AnthropicClient CreateDiscoveryClient() => new()
    {
        ApiKey = this.ApiKey, BaseUrl = this.Endpoint.AbsoluteUri,
        HttpClient = this.CreateHttpClient(), MaxRetries = 3
    };

    /// <summary>
    /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
    /// </summary>
    public void Dispose()
    {
        this.client.Dispose();
    }

    /// <summary>
    /// Converts supplied metadata and documented Messages endpoint behavior.
    /// </summary>
    internal static ModelInfo ConvertModelInfo(AnthropicModelInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        JsonElement raw = JsonSerializer.SerializeToElement(source);
        JsonElement identity = OptionalProperty(raw, "id");
        if (identity.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("Anthropic models must contain string IDs.");
        }

        string id = identity.GetString()!;
        JsonElement capabilities = OptionalProperty(raw, "capabilities");
        Modalities input = Modalities.Text;
        if (Supported(OptionalProperty(capabilities, "pdf_input")) == true)
        {
            input |= Modalities.Pdf;
        }

        if (Supported(OptionalProperty(capabilities, "image_input")) == true)
        {
            input |= Modalities.Image;
        }

        JsonElement displayName = OptionalProperty(raw, "display_name");
        string? name = displayName.ValueKind == JsonValueKind.Undefined ? null : displayName.GetString();
        return new ModelInfo(id)
        {
            Publisher = ModelPublishers.Anthropic,
            Name = string.IsNullOrWhiteSpace(name) ? id : name,
            ContextLength = source.MaxInputTokens is { } context ? checked((int)context) : null,
            MaxOutputTokens = source.MaxTokens is { } output ? checked((int)output) : null,
            InputModality = input,
            OutputModality = Modalities.Text,
            Reasoning = ConvertReasoning(capabilities),
            Capabilities = new ModelCapabilities { Chat = true, Functions = true },
            SupportedChatProtocols = [ChatProtocol.Messages]
        };
    }

    /// <summary>
    /// Reads an optional JSON property while rejecting malformed objects.
    /// </summary>
    private static JsonElement OptionalProperty(JsonElement source, string name)
    {
        if (source.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return default;
        }

        if (source.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Anthropic metadata must contain objects.");
        }
        
        return source.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? value : default;
    }

    /// <summary>
    /// Reads a supplied capability flag without treating an absent flag as false.
    /// </summary>
    private static bool? Supported(JsonElement source)
    {
        JsonElement value = OptionalProperty(source, "supported");
        return value.ValueKind switch
        {
            JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException("Anthropic capability support must be boolean.")
        };
    }

    /// <summary>
    /// Maps thinking and effort evidence independently of adaptive-thinking support.
    /// </summary>
    private static ReasoningCapabilities ConvertReasoning(JsonElement capabilities)
    {
        JsonElement thinking = OptionalProperty(capabilities, "thinking");
        bool? supported = Supported(thinking);
        bool? canDisable = Supported(OptionalProperty(OptionalProperty(thinking, "types"), "disabled"));
        JsonElement effort = OptionalProperty(capabilities, "effort");
        bool? effortSupported = Supported(effort);
        bool? low = Supported(OptionalProperty(effort, "low"));
        bool? medium = Supported(OptionalProperty(effort, "medium"));
        bool? high = Supported(OptionalProperty(effort, "high"));
        bool? xhigh = Supported(OptionalProperty(effort, "xhigh"));
        bool? max = Supported(OptionalProperty(effort, "max"));
        if (supported == false)
        {
            return ReasoningCapabilities.None;
        }

        bool knownEfforts = effortSupported is not null || low is not null || medium is not null || high is not null || xhigh is not null;
        List<ReasoningEffort>? efforts = knownEfforts ? [] : null;
        if (efforts is not null && canDisable == true)
        {
            efforts.Add(ReasoningEffort.None);
        }
        if (effortSupported != false)
        {
            if (low == true)
            {
                efforts!.Add(ReasoningEffort.Low);
            }
            if (medium == true)
            {
                efforts!.Add(ReasoningEffort.Medium);
            }
            if (high == true)
            {
                efforts!.Add(ReasoningEffort.High);
            }
            if (xhigh == true)
            {
                efforts!.Add(ReasoningEffort.ExtraHigh);
            }
        }

        return new ReasoningCapabilities
        {
            IsSupported = supported,
            CanDisable = canDisable,
            MaxReasoning = effortSupported == false ? false : max,
            SupportedEfforts = efforts
        };
    }

    /// <summary>
    /// Reads and validates every page of active models before publishing the catalog.
    /// </summary>
    protected override async Task<IReadOnlyList<ModelInfo>> EnumerateModelsAsync(CancellationToken cancellationToken)
    {
        List<ModelInfo> models = [];
        HashSet<string> visitedIds = new(StringComparer.Ordinal);
        ModelListParams parameters = new() { Lifecycle = [Lifecycle.Active], Limit = 1000 };
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using HttpResponse<ModelListPage> response = await this.client.Models.WithRawResponse.List(parameters, cancellationToken).ConfigureAwait(false);
            string body = await response.ReadAsString(cancellationToken).ConfigureAwait(false);
            using JsonDocument page = JsonDocument.Parse(body);
            if (page.RootElement.ValueKind != JsonValueKind.Object ||
                !page.RootElement.TryGetProperty("data", out JsonElement entries) || entries.ValueKind != JsonValueKind.Array ||
                !page.RootElement.TryGetProperty("has_more", out JsonElement more) ||
                more.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new JsonException("Anthropic model pages must contain a data array and a boolean has_more field.");
            }

            foreach (JsonElement entry in entries.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Anthropic model entries must be objects.");
                }

                AnthropicModelInfo source = entry.Deserialize<AnthropicModelInfo>()
                    ?? throw new JsonException("Anthropic model entries must not be null.");
                ModelInfo model = ConvertModelInfo(source);
                JsonElement lifecycle = OptionalProperty(entry, "lifecycle");
                if (lifecycle.ValueKind != JsonValueKind.Undefined && lifecycle.GetString() != "active")
                {
                    continue;
                }

                models.Add(model);
            }

            if (!more.GetBoolean())
            {
                break;
            }

            JsonElement last = OptionalProperty(page.RootElement, "last_id");
            string? lastId = last.ValueKind == JsonValueKind.Undefined ? null : last.GetString();
            if (string.IsNullOrWhiteSpace(lastId) || !visitedIds.Add(lastId))
            {
                throw new JsonException("Anthropic returned a missing or repeated model pagination ID.");
            }

            parameters = parameters with { AfterID = lastId };
        }

        return models;
    }
}
