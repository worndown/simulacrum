using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulacrum.AI.Providers.DeepSeek;

/// <summary>
/// The model list returned by DeepSeek.
/// </summary>
internal sealed class DeepSeekModelsResponse
{
    [JsonPropertyName("object")]
    public string? Object { get; init; }

    [JsonPropertyName("data")]
    public DeepSeekModel[]? Data { get; init; }
}

/// <summary>
/// DeepSeek model metadata before conversion to IModelInfo.
/// </summary>
internal sealed class DeepSeekModel
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("object")]
    public string? Object { get; init; }

    [JsonPropertyName("owned_by")]
    public string? OwnedBy { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("context_window")]
    public int? ContextWindow { get; init; }

    [JsonPropertyName("max_output_tokens")]
    public int? MaxOutputTokens { get; init; }

    [JsonPropertyName("input_modalities")]
    public string[]? InputModalities { get; init; }

    [JsonPropertyName("output_modalities")]
    public string[]? OutputModalities { get; init; }

    [JsonPropertyName("effort")]
    public DeepSeekEffort? Effort { get; init; }

    [JsonPropertyName("api_capabilities")]
    public JsonElement? ApiCapabilities { get; init; }
}

internal sealed class DeepSeekEffort
{
    [JsonPropertyName("supported_levels")]
    public string[]? SupportedLevels { get; init; }

    [JsonPropertyName("default_level")]
    public string? DefaultLevel { get; init; }
}
