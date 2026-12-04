using System.Text.Json.Serialization;

namespace Simulacrum.AI.Providers.OpenAI;

/// <summary>
/// A list of models returned by OpenAI.
/// </summary>
internal sealed class OpenAIModelsResponse
{
    /// <summary>
    /// Gets the API object type of the model list response.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; init; } = string.Empty;

    /// <summary>
    /// Gets the models included in the response.
    /// </summary>
    [JsonPropertyName("data")]
    public OpenAIModel[]? Data { get; init; }
}

/// <summary>
/// Basic OpenAI model metadata, before resolution against the registry.
/// </summary>
internal sealed class OpenAIModel
{
    /// <summary>
    /// Gets the model identifier used in API requests.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// Gets the API object type of the model metadata.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; init; } = string.Empty;

    /// <summary>Creation time expressed in Unix seconds.</summary>
    [JsonPropertyName("created")]
    public long Created { get; init; }

    /// <summary>
    /// Gets the organization that owns the model.
    /// </summary>
    [JsonPropertyName("owned_by")]
    public string OwnedBy { get; init; } = string.Empty;

    /// <summary>
    /// Gets the model's scheduled shutdown date, when supplied by the API.
    /// </summary>
    [JsonPropertyName("shutdown_date")]
    public string? ShutdownDate { get; init; }
}