using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Core;

/// <summary>
/// Validates local model metadata and resolves explicit per-request reasoning controls.
/// </summary>
internal static class ReasoningValidation
{
    /// <summary>
    /// Resolves explicit reasoning controls without consulting model capabilities.
    /// </summary>
    public static ReasoningSelection ResolveOptions(ChatOptions? options)
    {
        if (options is null)
        {
            return default;
        }

        string? effortOverride = options.ReasoningEffortOverride;
        if (effortOverride == string.Empty)
        {
            effortOverride = null;
        }
        
        if (effortOverride is not null and not ("minimal" or "max"))
        {
            throw new ArgumentException($"Invalid reasoning effort override '{effortOverride}'. Expected 'minimal' or 'max'.", nameof(options));
        }

        if (options.Reasoning?.Effort is { } effort && !Enum.IsDefined(effort))
        {
            throw new ArgumentOutOfRangeException(nameof(options), effort, "Undefined reasoning effort.");
        }
        
        if (options.Reasoning?.Output is { } output && !Enum.IsDefined(output))
        {
            throw new ArgumentOutOfRangeException(nameof(options), output, "Undefined reasoning output.");
        }
        
        if (options.MaxOutputTokens is <= 0 || options.TopK is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Token budgets and TopK must be positive.");
        }

        ValidateNumber(options.Temperature, 0, 2, nameof(options.Temperature));
        ValidateNumber(options.TopP, 0, 1, nameof(options.TopP));
        ValidateNumber(options.FrequencyPenalty, -2, 2, nameof(options.FrequencyPenalty));
        ValidateNumber(options.PresencePenalty, -2, 2, nameof(options.PresencePenalty));

        return new(effortOverride is null ? options.Reasoning?.Effort : null, effortOverride, options.Reasoning?.Output);
    }
    
    /// <summary>
    /// Validates reasoning capability consistency, returning the validated model.
    /// </summary>
    public static ModelInfo ValidateModel(ModelInfo modelInfo)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        if (modelInfo.Reasoning is not { } reasoning)
        {
            throw new ArgumentException("Model info is missing reasoning capabilities.", nameof(modelInfo));
        }

        IReadOnlyList<ReasoningEffort>? efforts = reasoning.SupportedEfforts;
        if (efforts is not null)
        {
            if (efforts.Any(effort => !Enum.IsDefined(effort)))
            {
                throw new ArgumentException("Model info has undefined reasoning efforts.", nameof(modelInfo));
            }
            if (efforts.Distinct().Count() != efforts.Count)
            {
                throw new ArgumentException("Model info has duplicate reasoning efforts.", nameof(modelInfo));
            }
        }

        if (reasoning.IsSupported == false)
        {
            if (reasoning.CanDisable == true ||
                reasoning.MinimalReasoning == true ||
                reasoning.MaxReasoning == true ||
                efforts?.Any(effort => effort != ReasoningEffort.None) == true)
            {
                throw new ArgumentException($"Model '{modelInfo.Id}' does not support reasoning but advertises reasoning capabilities.", nameof(modelInfo));
            }
        }
        else if (reasoning.IsSupported == true && efforts is not null)
        {
            if (reasoning.CanDisable is { } canDisable && canDisable != efforts.Contains(ReasoningEffort.None))
            {
                throw new ArgumentException($"Model '{modelInfo.Id}' has inconsistent CanDisable and supported reasoning efforts.", nameof(modelInfo));
            }

        }

        return modelInfo;
    }

    /// <summary>
    /// Validates request reasoning controls and resolves the supported effort, override, and output selection.
    /// </summary>
    public static ReasoningSelection ResolveOptions(ModelInfo modelInfo, ChatOptions? options)
    {
        // Validate capability consistency before resolving request controls.
        ValidateModel(modelInfo);
        if (options is null)
        {
            return default;
        }

        string? effortOverride = options.ReasoningEffortOverride;
        if (effortOverride == string.Empty)
        {
            effortOverride = null;
        }

        if (effortOverride is not null && effortOverride is not ("minimal" or "max"))
        {
            throw new ArgumentException($"Invalid reasoning effort override '{effortOverride}'. Expected 'minimal' or 'max'.", nameof(options));
        }

        ReasoningOutput? output = options.Reasoning?.Output;
        if (output is { } outputValue && !Enum.IsDefined(outputValue))
        {
            throw new ArgumentOutOfRangeException(nameof(options), outputValue, "Undefined reasoning output.");
        }

        ReasoningCapabilities reasoning = modelInfo.Reasoning;
        ReasoningEffort? effort = effortOverride is null ? options.Reasoning?.Effort : null;
        if (effort is { } effortValue && !Enum.IsDefined(effortValue))
        {
            throw new ArgumentOutOfRangeException(nameof(options), effortValue, "Undefined reasoning effort.");
        }

        if (effortOverride is not null)
        {
            bool supported = reasoning.IsSupported == true &&
                             (effortOverride == "minimal" ? reasoning.MinimalReasoning : reasoning.MaxReasoning) == true;
            if (!supported)
            {
                throw Unsupported(modelInfo, $"reasoning effort override '{effortOverride}'");
            }
        }

        if (reasoning.IsSupported != true)
        {
            if (effort is not null and not ReasoningEffort.None || output is ReasoningOutput.Summary or ReasoningOutput.Full)
            {
                throw Unsupported(modelInfo, "reasoning");
            }

            // Explicit None is harmless when reasoning is absent; do not send native controls.
            return default;
        }

        if (effort is { } requestedEffort)
        {
            bool supported = requestedEffort == ReasoningEffort.None
                ? reasoning.CanDisable == true
                : reasoning.SupportedEfforts?.Contains(requestedEffort) == true;
            if (!supported)
            {
                string supportedValues = reasoning.SupportedEfforts is { } knownEfforts
                    ? $"Supported values are: {string.Join(", ", knownEfforts)}."
                    : "The provider did not advertise supported effort values; omit the effort to use its default.";
                throw new SimulacrumException(null,
                    $"Model '{modelInfo.Id}' does not support reasoning effort '{requestedEffort}'.{Environment.NewLine}{supportedValues}");
            }
        }

        return new(effort, effortOverride, output);
    }

    /// <summary>
    /// Creates an exception describing a reasoning setting unsupported by the model.
    /// </summary>
    public static SimulacrumException Unsupported(ModelInfo modelInfo, string setting)
        => new(null, $"Model '{modelInfo.Id}' does not support {setting}.");

    /// <summary>
    /// Validates that a nullable number is finite and within the specified range.
    /// </summary>
    private static void ValidateNumber(float? value, float minimum, float maximum, string name)
    {
        if (value is { } number && (!float.IsFinite(number) || number < minimum || number > maximum))
        {
            throw new ArgumentOutOfRangeException(name, number, $"Expected a finite value between {minimum} and {maximum}.");
        }
    }
}

/// <summary>
/// Contains the validated reasoning effort, effort override, and output selection for a model request.
/// </summary>
/// <param name="Effort">The validated reasoning effort, or null to use the provider default or override.</param>
/// <param name="Override">The validated effort override, when specified.</param>
/// <param name="Output">The requested reasoning output, when specified.</param>
internal readonly record struct ReasoningSelection(ReasoningEffort? Effort, string? Override, ReasoningOutput? Output);
