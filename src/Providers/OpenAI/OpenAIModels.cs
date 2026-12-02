using System.Text.Json.Serialization;

namespace Simulacrum.AI.Providers;

/// <summary>
/// A list of models returned by OpenAI.
/// </summary>
internal sealed class OpenAIModelsResponse
{
    [JsonPropertyName("object")]
    public string Object { get; init; } = string.Empty;

    [JsonPropertyName("data")]
    public OpenAIModel[]? Data { get; init; }
}

/// <summary>
/// Basic OpenAI model metadata, before resolution against the registry.
/// </summary>
internal sealed class OpenAIModel
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("object")]
    public string Object { get; init; } = string.Empty;

    /// <summary>Creation time expressed in Unix seconds.</summary>
    [JsonPropertyName("created")]
    public long Created { get; init; }

    [JsonPropertyName("owned_by")]
    public string OwnedBy { get; init; } = string.Empty;

    [JsonPropertyName("shutdown_date")]
    public string? ShutdownDate { get; init; }
}
