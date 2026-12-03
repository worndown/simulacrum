using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulacrum.AI.Providers.DeepSeek;

/// <summary>
/// The model list returned by DeepSeek.
/// </summary>
internal sealed class DeepSeekModelsResponse
{
    /// <summary>
    /// Gets the API object type of the model list response.
    /// </summary>
    [JsonPropertyName("object")]
    public string? Object { get; init; }

    /// <summary>
    /// Gets the models included in the response.
    /// </summary>
    [JsonPropertyName("data")]
    public DeepSeekModel[]? Data { get; init; }
}

/// <summary>
/// DeepSeek model metadata before conversion to IModelInfo.
/// </summary>
internal sealed class DeepSeekModel
{
    /// <summary>
    /// Gets the model identifier used in API requests.
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// Gets the API object type of the model metadata.
    /// </summary>
    [JsonPropertyName("object")]
    public string? Object { get; init; }

    /// <summary>
    /// Gets the organization that owns the model.
    /// </summary>
    [JsonPropertyName("owned_by")]
    public string? OwnedBy { get; init; }

    /// <summary>
    /// Gets the display name of the model.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// Gets the context window size in tokens.
    /// </summary>
    [JsonPropertyName("context_window")]
    public int? ContextWindow { get; init; }

    /// <summary>
    /// Gets the maximum number of output tokens.
    /// </summary>
    [JsonPropertyName("max_output_tokens")]
    public int? MaxOutputTokens { get; init; }

    /// <summary>
    /// Gets the input modality names advertised by the model.
    /// </summary>
    [JsonPropertyName("input_modalities")]
    public string[]? InputModalities { get; init; }

    /// <summary>
    /// Gets the output modality names advertised by the model.
    /// </summary>
    [JsonPropertyName("output_modalities")]
    public string[]? OutputModalities { get; init; }

    /// <summary>
    /// Gets the model's reasoning effort metadata.
    /// </summary>
    [JsonPropertyName("effort")]
    public DeepSeekEffort? Effort { get; init; }

    /// <summary>
    /// Gets API capability metadata in its original JSON representation.
    /// </summary>
    [JsonPropertyName("api_capabilities")]
    public JsonElement? ApiCapabilities { get; init; }
}

/// <summary>
/// Describes the reasoning effort levels advertised by DeepSeek.
/// </summary>
internal sealed class DeepSeekEffort
{
    /// <summary>
    /// Gets the supported reasoning effort level names.
    /// </summary>
    [JsonPropertyName("supported_levels")]
    public string[]? SupportedLevels { get; init; }

    /// <summary>
    /// Gets the default reasoning effort level name.
    /// </summary>
    [JsonPropertyName("default_level")]
    public string? DefaultLevel { get; init; }
}
