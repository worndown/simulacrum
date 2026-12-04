using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulacrum.AI.Providers.OpenRouter;

/// <summary>
/// A page of models returned by OpenRouter.
/// </summary>
internal sealed class OpenRouterModelsResponse
{
    /// <summary>
    /// Gets the models included in this response page.
    /// </summary>
    [JsonPropertyName("data")]
    public OpenRouterModel[]? Data { get; init; }

    /// <summary>
    /// Gets the total model count advertised by the API.
    /// </summary>
    [JsonPropertyName("total_count")]
    public int? TotalCount { get; init; }

    /// <summary>
    /// Gets pagination links for the model list response.
    /// </summary>
    [JsonPropertyName("links")]
    public OpenRouterPaginationLinks? Links { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Contains pagination links for an OpenRouter model list response.
/// </summary>
internal sealed class OpenRouterPaginationLinks
{
    /// <summary>
    /// Gets the next model page URL, or null when no next page is advertised.
    /// </summary>
    [JsonPropertyName("next")]
    public string? Next { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// OpenRouter model metadata, before conversion to IModelInfo.
/// </summary>
internal sealed class OpenRouterModel
{
    /// <summary>
    /// Gets the model identifier used in API requests.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    /// <summary>
    /// Gets the canonical model slug advertised by OpenRouter.
    /// </summary>
    [JsonPropertyName("canonical_slug")]
    public string CanonicalSlug { get; init; } = string.Empty;

    /// <summary>
    /// Gets the associated Hugging Face model identifier, when available.
    /// </summary>
    [JsonPropertyName("hugging_face_id")]
    public string? HuggingFaceId { get; init; }

    /// <summary>
    /// Gets the display name of the model.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Creation time expressed in Unix seconds.</summary>
    [JsonPropertyName("created")]
    public long Created { get; init; }

    /// <summary>
    /// Gets the description of the model.
    /// </summary>
    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// Gets the context window size in tokens.
    /// </summary>
    [JsonPropertyName("context_length")]
    public int ContextLength { get; init; }

    /// <summary>
    /// Gets the model's modality and tokenizer metadata.
    /// </summary>
    [JsonPropertyName("architecture")]
    public OpenRouterArchitecture? Architecture { get; init; }

    /// <summary>
    /// Gets model prices in their original API representation.
    /// </summary>
    [JsonPropertyName("pricing")]
    public OpenRouterPricing? Pricing { get; init; }

    /// <summary>
    /// Gets token limits and moderation settings for the top provider.
    /// </summary>
    [JsonPropertyName("top_provider")]
    public OpenRouterTopProvider? TopProvider { get; init; }

    // These fields are null throughout the supplied response; retain future values as raw JSON.
    /// <summary>
    /// Gets per-request limits in their original JSON representation.
    /// </summary>
    [JsonPropertyName("per_request_limits")]
    public JsonElement? PerRequestLimits { get; init; }

    /// <summary>
    /// Gets the request parameter names supported by the model.
    /// </summary>
    [JsonPropertyName("supported_parameters")]
    public string[] SupportedParameters { get; init; } = [];

    /// <summary>
    /// Gets the model's default sampling and penalty settings.
    /// </summary>
    [JsonPropertyName("default_parameters")]
    public OpenRouterDefaultParameters? DefaultParameters { get; init; }

    /// <summary>
    /// Gets supported voice metadata in its original JSON representation.
    /// </summary>
    [JsonPropertyName("supported_voices")]
    public JsonElement? SupportedVoices { get; init; }

    /// <summary>
    /// Gets the model's advertised knowledge cutoff.
    /// </summary>
    [JsonPropertyName("knowledge_cutoff")]
    public string? KnowledgeCutoff { get; init; }

    /// <summary>
    /// Gets model expiration metadata in its original JSON representation.
    /// </summary>
    [JsonPropertyName("expiration_date")]
    public JsonElement? ExpirationDate { get; init; }

    /// <summary>
    /// Gets links to additional model information.
    /// </summary>
    [JsonPropertyName("links")]
    public OpenRouterModelLinks? Links { get; init; }

    /// <summary>
    /// Gets the endpoint identifiers advertised for the model.
    /// </summary>
    [JsonPropertyName("endpoints")]
    public string[] Endpoints { get; init; } = [];

    /// <summary>
    /// Gets the model targeted by this alias, when applicable.
    /// </summary>
    [JsonPropertyName("alias_target")]
    public OpenRouterAliasTarget? AliasTarget { get; init; }

    /// <summary>
    /// Gets the model's advertised reasoning defaults and controls.
    /// </summary>
    [JsonPropertyName("reasoning")]
    public OpenRouterReasoning? Reasoning { get; init; }

    /// <summary>
    /// Gets external benchmark results for the model.
    /// </summary>
    [JsonPropertyName("benchmarks")]
    public OpenRouterBenchmarks? Benchmarks { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Describes a model's modalities, tokenizer, and instruction format.
/// </summary>
internal sealed class OpenRouterArchitecture
{
    /// <summary>
    /// Gets the combined input and output modality description.
    /// </summary>
    [JsonPropertyName("modality")]
    public string Modality { get; init; } = string.Empty;

    /// <summary>
    /// Gets the input modality names advertised by the model.
    /// </summary>
    [JsonPropertyName("input_modalities")]
    public string[] InputModalities { get; init; } = [];

    /// <summary>
    /// Gets the output modality names advertised by the model.
    /// </summary>
    [JsonPropertyName("output_modalities")]
    public string[] OutputModalities { get; init; } = [];

    /// <summary>
    /// Gets the tokenizer identifier advertised for the model.
    /// </summary>
    [JsonPropertyName("tokenizer")]
    public string Tokenizer { get; init; } = string.Empty;

    /// <summary>
    /// Gets instruction format metadata in its original JSON representation.
    /// </summary>
    [JsonPropertyName("instruct_type")]
    public JsonElement? InstructType { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Prices in their original string representation and API units.
/// </summary>
internal sealed class OpenRouterPricing
{
    /// <summary>
    /// Gets the prompt token price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("prompt")]
    public string? Prompt { get; init; }

    /// <summary>
    /// Gets the completion token price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("completion")]
    public string? Completion { get; init; }

    /// <summary>
    /// Gets the cached input read price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_cache_read")]
    public string? InputCacheRead { get; init; }

    /// <summary>
    /// Gets the input cache write price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_cache_write")]
    public string? InputCacheWrite { get; init; }

    /// <summary>
    /// Gets the one-hour input cache write price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_cache_write_1h")]
    public string? InputCacheWrite1H { get; init; }

    /// <summary>
    /// Gets the image input price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("image")]
    public string? Image { get; init; }

    /// <summary>
    /// Gets the image output price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("image_output")]
    public string? ImageOutput { get; init; }

    /// <summary>
    /// Gets the audio price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("audio")]
    public string? Audio { get; init; }

    /// <summary>
    /// Gets the cached audio input price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_audio_cache")]
    public string? InputAudioCache { get; init; }

    /// <summary>
    /// Gets the internal reasoning price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("internal_reasoning")]
    public string? InternalReasoning { get; init; }

    /// <summary>
    /// Gets the web search price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("web_search")]
    public string? WebSearch { get; init; }

    /// <summary>
    /// Gets alternate prices and their applicability conditions.
    /// </summary>
    [JsonPropertyName("overrides")]
    public OpenRouterPricingOverride[]? Overrides { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Describes alternate model prices and the conditions under which they apply.
/// </summary>
internal sealed class OpenRouterPricingOverride
{
    /// <summary>
    /// Gets the minimum prompt token count required for this pricing override.
    /// </summary>
    [JsonPropertyName("min_prompt_tokens")]
    public int? MinPromptTokens { get; init; }

    /// <summary>
    /// Gets the UTC start value for the pricing override's active time window.
    /// </summary>
    [JsonPropertyName("utc_start")]
    public int? UtcStart { get; init; }

    /// <summary>
    /// Gets the UTC end value for the pricing override's active time window.
    /// </summary>
    [JsonPropertyName("utc_end")]
    public int? UtcEnd { get; init; }

    /// <summary>
    /// Gets the UTC day names on which the pricing override applies.
    /// </summary>
    [JsonPropertyName("utc_days")]
    public string[]? UtcDays { get; init; }

    /// <summary>
    /// Gets the prompt token price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("prompt")]
    public string? Prompt { get; init; }

    /// <summary>
    /// Gets the completion token price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("completion")]
    public string? Completion { get; init; }

    /// <summary>
    /// Gets the cached input read price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_cache_read")]
    public string? InputCacheRead { get; init; }

    /// <summary>
    /// Gets the input cache write price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_cache_write")]
    public string? InputCacheWrite { get; init; }

    /// <summary>
    /// Gets the one-hour input cache write price in its original string representation and API units.
    /// </summary>
    [JsonPropertyName("input_cache_write_1h")]
    public string? InputCacheWrite1H { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Describes token limits and moderation settings for the model's top provider.
/// </summary>
internal sealed class OpenRouterTopProvider
{
    /// <summary>
    /// Gets the context window size in tokens.
    /// </summary>
    [JsonPropertyName("context_length")]
    public int? ContextLength { get; init; }

    /// <summary>
    /// Gets the maximum number of completion tokens supported by the provider.
    /// </summary>
    [JsonPropertyName("max_completion_tokens")]
    public int? MaxCompletionTokens { get; init; }

    /// <summary>
    /// Gets whether the provider moderates requests to the model.
    /// </summary>
    [JsonPropertyName("is_moderated")]
    public bool? IsModerated { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Contains default sampling and penalty settings advertised for a model.
/// </summary>
internal sealed class OpenRouterDefaultParameters
{
    /// <summary>
    /// Gets the default sampling temperature.
    /// </summary>
    [JsonPropertyName("temperature")]
    public double? Temperature { get; init; }

    /// <summary>
    /// Gets the default nucleus sampling probability threshold.
    /// </summary>
    [JsonPropertyName("top_p")]
    public double? TopP { get; init; }

    /// <summary>
    /// Gets the default number of top token candidates considered during sampling.
    /// </summary>
    [JsonPropertyName("top_k")]
    public int? TopK { get; init; }

    /// <summary>
    /// Gets the default penalty based on how often a token has occurred.
    /// </summary>
    [JsonPropertyName("frequency_penalty")]
    public double? FrequencyPenalty { get; init; }

    /// <summary>
    /// Gets the default penalty for tokens that have already occurred.
    /// </summary>
    [JsonPropertyName("presence_penalty")]
    public double? PresencePenalty { get; init; }

    /// <summary>
    /// Gets the default repetition penalty.
    /// </summary>
    [JsonPropertyName("repetition_penalty")]
    public double? RepetitionPenalty { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Contains links to additional information about a model.
/// </summary>
internal sealed class OpenRouterModelLinks
{
    /// <summary>
    /// Gets the URL for additional model details.
    /// </summary>
    [JsonPropertyName("details")]
    public string? Details { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Identifies the model targeted by an OpenRouter alias.
/// </summary>
internal sealed class OpenRouterAliasTarget
{
    /// <summary>
    /// Gets the display name of the model.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Gets the target model's slug.
    /// </summary>
    [JsonPropertyName("slug")]
    public string Slug { get; init; } = string.Empty;

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Describes reasoning defaults and controls advertised for a model.
/// </summary>
internal sealed class OpenRouterReasoning
{
    /// <summary>
    /// Gets whether reasoning is required for the model.
    /// </summary>
    [JsonPropertyName("mandatory")]
    public bool? Mandatory { get; init; }

    /// <summary>
    /// Gets whether reasoning is enabled by default.
    /// </summary>
    [JsonPropertyName("default_enabled")]
    public bool? DefaultEnabled { get; init; }

    /// <summary>
    /// Gets the supported reasoning effort names.
    /// </summary>
    [JsonPropertyName("supported_efforts")]
    public string[]? SupportedEfforts { get; init; }

    /// <summary>
    /// Gets the default reasoning effort name.
    /// </summary>
    [JsonPropertyName("default_effort")]
    public string? DefaultEffort { get; init; }

    /// <summary>
    /// Gets whether a maximum reasoning token budget can be specified.
    /// </summary>
    [JsonPropertyName("supports_max_tokens")]
    public bool? SupportsMaxTokens { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Contains external benchmark results advertised for a model.
/// </summary>
internal sealed class OpenRouterBenchmarks
{
    /// <summary>
    /// Gets the model's Artificial Analysis benchmark indices.
    /// </summary>
    [JsonPropertyName("artificial_analysis")]
    public OpenRouterArtificialAnalysisBenchmark? ArtificialAnalysis { get; init; }

    /// <summary>
    /// Gets the model's Design Arena benchmark results.
    /// </summary>
    [JsonPropertyName("design_arena")]
    public OpenRouterDesignArenaBenchmark[]? DesignArena { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Contains model benchmark indices from Artificial Analysis.
/// </summary>
internal sealed class OpenRouterArtificialAnalysisBenchmark
{
    /// <summary>
    /// Gets the Artificial Analysis intelligence index.
    /// </summary>
    [JsonPropertyName("intelligence_index")]
    public double? IntelligenceIndex { get; init; }

    /// <summary>
    /// Gets the Artificial Analysis coding index.
    /// </summary>
    [JsonPropertyName("coding_index")]
    public double? CodingIndex { get; init; }

    /// <summary>
    /// Gets the Artificial Analysis agentic index.
    /// </summary>
    [JsonPropertyName("agentic_index")]
    public double? AgenticIndex { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}

/// <summary>
/// Contains a model's ranking and performance in a Design Arena category.
/// </summary>
internal sealed class OpenRouterDesignArenaBenchmark
{
    /// <summary>
    /// Gets the Design Arena identifier.
    /// </summary>
    [JsonPropertyName("arena")]
    public string Arena { get; init; } = string.Empty;

    /// <summary>
    /// Gets the benchmark category within the arena.
    /// </summary>
    [JsonPropertyName("category")]
    public string Category { get; init; } = string.Empty;

    /// <summary>
    /// Gets the model's Elo rating in the arena category.
    /// </summary>
    [JsonPropertyName("elo")]
    public int Elo { get; init; }

    /// <summary>
    /// Gets the model's rank in the arena category.
    /// </summary>
    [JsonPropertyName("rank")]
    public int Rank { get; init; }

    /// <summary>
    /// Gets the model's win rate in the arena category.
    /// </summary>
    [JsonPropertyName("win_rate")]
    public double WinRate { get; init; }

    /// <summary>
    /// Gets additional JSON properties retained from the API response.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalProperties { get; init; }
}