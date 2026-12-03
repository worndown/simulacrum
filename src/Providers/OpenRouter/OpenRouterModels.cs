using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulacrum.AI.Providers;

/// <summary>
/// A page of models returned by OpenRouter.
/// </summary>
internal sealed class OpenRouterModelsResponse
{
    [JsonPropertyName("data")]
    public OpenRouterModel[]? Data { get; init; }

    [JsonPropertyName("total_count")]
    public int? TotalCount { get; init; }

    [JsonPropertyName("links")]
    public OpenRouterPaginationLinks? Links { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterPaginationLinks
{
    [JsonPropertyName("next")]
    public string? Next { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// OpenRouter model metadata, before conversion to IModelInfo.
/// </summary>
internal sealed class OpenRouterModel
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("canonical_slug")]
    public string CanonicalSlug { get; init; } = string.Empty;

    [JsonPropertyName("hugging_face_id")]
    public string? HuggingFaceId { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Creation time expressed in Unix seconds.</summary>
    [JsonPropertyName("created")]
    public long Created { get; init; }

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("context_length")]
    public int ContextLength { get; init; }

    [JsonPropertyName("architecture")]
    public OpenRouterArchitecture? Architecture { get; init; }

    [JsonPropertyName("pricing")]
    public OpenRouterPricing? Pricing { get; init; }

    [JsonPropertyName("top_provider")]
    public OpenRouterTopProvider? TopProvider { get; init; }

    // These fields are null throughout the supplied response; retain future values as raw JSON.
    [JsonPropertyName("per_request_limits")]
    public JsonElement? PerRequestLimits { get; init; }

    [JsonPropertyName("supported_parameters")]
    public string[] SupportedParameters { get; init; } = [];

    [JsonPropertyName("default_parameters")]
    public OpenRouterDefaultParameters? DefaultParameters { get; init; }

    [JsonPropertyName("supported_voices")]
    public JsonElement? SupportedVoices { get; init; }

    [JsonPropertyName("knowledge_cutoff")]
    public string? KnowledgeCutoff { get; init; }

    [JsonPropertyName("expiration_date")]
    public JsonElement? ExpirationDate { get; init; }

    [JsonPropertyName("links")]
    public OpenRouterModelLinks? Links { get; init; }

    [JsonPropertyName("endpoints")]
    public string[] Endpoints { get; init; } = [];

    [JsonPropertyName("alias_target")]
    public OpenRouterAliasTarget? AliasTarget { get; init; }

    [JsonPropertyName("reasoning")]
    public OpenRouterReasoning? Reasoning { get; init; }

    [JsonPropertyName("benchmarks")]
    public OpenRouterBenchmarks? Benchmarks { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterArchitecture
{
    [JsonPropertyName("modality")]
    public string Modality { get; init; } = string.Empty;

    [JsonPropertyName("input_modalities")]
    public string[] InputModalities { get; init; } = [];

    [JsonPropertyName("output_modalities")]
    public string[] OutputModalities { get; init; } = [];

    [JsonPropertyName("tokenizer")]
    public string Tokenizer { get; init; } = string.Empty;

    [JsonPropertyName("instruct_type")]
    public JsonElement? InstructType { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Prices in their original string representation and API units.
/// </summary>
internal sealed class OpenRouterPricing
{
    [JsonPropertyName("prompt")]
    public string? Prompt { get; init; }

    [JsonPropertyName("completion")]
    public string? Completion { get; init; }

    [JsonPropertyName("input_cache_read")]
    public string? InputCacheRead { get; init; }

    [JsonPropertyName("input_cache_write")]
    public string? InputCacheWrite { get; init; }

    [JsonPropertyName("input_cache_write_1h")]
    public string? InputCacheWrite1H { get; init; }

    [JsonPropertyName("image")]
    public string? Image { get; init; }

    [JsonPropertyName("image_output")]
    public string? ImageOutput { get; init; }

    [JsonPropertyName("audio")]
    public string? Audio { get; init; }

    [JsonPropertyName("input_audio_cache")]
    public string? InputAudioCache { get; init; }

    [JsonPropertyName("internal_reasoning")]
    public string? InternalReasoning { get; init; }

    [JsonPropertyName("web_search")]
    public string? WebSearch { get; init; }

    [JsonPropertyName("overrides")]
    public OpenRouterPricingOverride[]? Overrides { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterPricingOverride
{
    [JsonPropertyName("min_prompt_tokens")]
    public int? MinPromptTokens { get; init; }

    [JsonPropertyName("utc_start")]
    public int? UtcStart { get; init; }

    [JsonPropertyName("utc_end")]
    public int? UtcEnd { get; init; }

    [JsonPropertyName("utc_days")]
    public string[]? UtcDays { get; init; }

    [JsonPropertyName("prompt")]
    public string? Prompt { get; init; }

    [JsonPropertyName("completion")]
    public string? Completion { get; init; }

    [JsonPropertyName("input_cache_read")]
    public string? InputCacheRead { get; init; }

    [JsonPropertyName("input_cache_write")]
    public string? InputCacheWrite { get; init; }

    [JsonPropertyName("input_cache_write_1h")]
    public string? InputCacheWrite1H { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterTopProvider
{
    [JsonPropertyName("context_length")]
    public int? ContextLength { get; init; }

    [JsonPropertyName("max_completion_tokens")]
    public int? MaxCompletionTokens { get; init; }

    [JsonPropertyName("is_moderated")]
    public bool? IsModerated { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterDefaultParameters
{
    [JsonPropertyName("temperature")]
    public double? Temperature { get; init; }

    [JsonPropertyName("top_p")]
    public double? TopP { get; init; }

    [JsonPropertyName("top_k")]
    public int? TopK { get; init; }

    [JsonPropertyName("frequency_penalty")]
    public double? FrequencyPenalty { get; init; }

    [JsonPropertyName("presence_penalty")]
    public double? PresencePenalty { get; init; }

    [JsonPropertyName("repetition_penalty")]
    public double? RepetitionPenalty { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterModelLinks
{
    [JsonPropertyName("details")]
    public string? Details { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterAliasTarget
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("slug")]
    public string Slug { get; init; } = string.Empty;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterReasoning
{
    [JsonPropertyName("mandatory")]
    public bool? Mandatory { get; init; }

    [JsonPropertyName("default_enabled")]
    public bool? DefaultEnabled { get; init; }

    [JsonPropertyName("supported_efforts")]
    public string[]? SupportedEfforts { get; init; }

    [JsonPropertyName("default_effort")]
    public string? DefaultEffort { get; init; }

    [JsonPropertyName("supports_max_tokens")]
    public bool? SupportsMaxTokens { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterBenchmarks
{
    [JsonPropertyName("artificial_analysis")]
    public OpenRouterArtificialAnalysisBenchmark? ArtificialAnalysis { get; init; }

    [JsonPropertyName("design_arena")]
    public OpenRouterDesignArenaBenchmark[]? DesignArena { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterArtificialAnalysisBenchmark
{
    [JsonPropertyName("intelligence_index")]
    public double? IntelligenceIndex { get; init; }

    [JsonPropertyName("coding_index")]
    public double? CodingIndex { get; init; }

    [JsonPropertyName("agentic_index")]
    public double? AgenticIndex { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

internal sealed class OpenRouterDesignArenaBenchmark
{
    [JsonPropertyName("arena")]
    public string Arena { get; init; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; init; } = string.Empty;

    [JsonPropertyName("elo")]
    public int Elo { get; init; }

    [JsonPropertyName("rank")]
    public int Rank { get; init; }

    [JsonPropertyName("win_rate")]
    public double WinRate { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}
