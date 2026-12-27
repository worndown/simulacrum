using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

/// <summary>
/// Describes how a model handles reasoning/thinking.
/// </summary>
public sealed record ReasoningCapabilities
{
    /// <summary>
    /// Whether the model supports reasoning.
    /// </summary>
    public bool? IsSupported { get; init; }

    /// <summary>
    /// Whether reasoning can be fully disabled (mapped to "none" / off).
    /// When false, an explicit None effort is rejected; omit effort to use the provider default.
    /// </summary>
    public bool? CanDisable { get; init; }

    /// <summary>
    /// Whether model supports the 'minimal' reasoning effort.
    /// </summary>
    public bool? MinimalReasoning { get; init; }

    /// <summary>
    /// Whether model supports the 'max' reasoning effort.
    /// </summary>
    public bool? MaxReasoning { get; init; }

    /// <summary>
    /// The advertised standard efforts. Null means unknown; an empty list advertises no efforts.
    /// The input collection is copied into a read-only snapshot.
    /// </summary>
    public IReadOnlyList<ReasoningEffort>? SupportedEfforts
    {
        get;
        init => field = value is null ? null : Array.AsReadOnly(value.ToArray());
    }

    #region Presets

    /// <summary>
    /// A preset for models that do not support reasoning.
    /// </summary>
    public static readonly ReasoningCapabilities None = new()
    {
        IsSupported = false,
        CanDisable = false,
        MinimalReasoning = false,
        MaxReasoning = false,
        SupportedEfforts = []
    };

    /// <summary>
    /// A preset for mandatory reasoning with medium, high, and extra-high effort levels.
    /// </summary>
    public static readonly ReasoningCapabilities MandatoryPro = new()
    {
        IsSupported = true,
        CanDisable = false,
        MinimalReasoning = false,
        MaxReasoning = false,
        SupportedEfforts = [ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
    };

    /// <summary>
    /// A preset for optional reasoning with standard effort levels and no minimal or max control.
    /// </summary>
    public static readonly ReasoningCapabilities Optional = new()
    {
        IsSupported = true,
        CanDisable = true,
        MinimalReasoning = false,
        MaxReasoning = false,
        SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
    };

    /// <summary>
    /// A preset for mandatory reasoning with standard nonzero effort levels and a max control.
    /// </summary>
    public static readonly ReasoningCapabilities MandatoryMax = new()
    {
        IsSupported = true,
        CanDisable = false,
        MinimalReasoning = false,
        MaxReasoning = true,
        SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
    };

    /// <summary>
    /// A preset for optional reasoning with standard effort levels and a max control.
    /// </summary>
    public static readonly ReasoningCapabilities OptionalMax = new()
    {
        IsSupported = true,
        CanDisable = true,
        MinimalReasoning = false,
        MaxReasoning = true,
        SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High, ReasoningEffort.ExtraHigh]
    };

    /// <summary>
    /// A preset for Gemini models with mandatory low, medium, or high reasoning effort.
    /// </summary>
    public static readonly ReasoningCapabilities Gemini4 = new()
    {
        IsSupported = true,
        CanDisable = false,
        MinimalReasoning = false,
        MaxReasoning = false,
        SupportedEfforts = [ReasoningEffort.Low, ReasoningEffort.Medium, ReasoningEffort.High]
    };

    /// <summary>
    /// A preset for DeepSeek models with optional low or high reasoning effort and a max control.
    /// </summary>
    public static readonly ReasoningCapabilities DeepSeek4 = new()
    {
        IsSupported = true,
        CanDisable = true,
        MinimalReasoning = false,
        MaxReasoning = true,
        SupportedEfforts = [ReasoningEffort.None, ReasoningEffort.Low, ReasoningEffort.High]
    };

    #endregion
}
