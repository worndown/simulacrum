using Microsoft.Extensions.AI;
using Simulacrum.AI.Core.Extensions;

namespace Simulacrum.AI.Core;

/// <summary>
/// Validates model metadata and resolves per-request reasoning controls.
/// </summary>
internal static class ReasoningValidation
{
    /// <summary>
    /// Validates model identity, token limits, and reasoning capability consistency, returning the validated model.
    /// </summary>
    public static IModelInfo ValidateModel(IModelInfo modelInfo)
    {
        ArgumentNullException.ThrowIfNull(modelInfo);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelInfo.Publisher, nameof(modelInfo));
        ArgumentException.ThrowIfNullOrWhiteSpace(modelInfo.Id, nameof(modelInfo));
        ArgumentException.ThrowIfNullOrWhiteSpace(modelInfo.Name, nameof(modelInfo));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modelInfo.MaxTokens, nameof(modelInfo));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modelInfo.ContextLength, nameof(modelInfo));
        if (modelInfo.Reasoning is not { } reasoning)
        {
            throw new ArgumentException("Model info is missing reasoning capabilities.", nameof(modelInfo));
        }

        ReasoningEffort[]? efforts = reasoning.SupportedEfforts;
        if (efforts is not null)
        {
            if (efforts.Any(effort => !Enum.IsDefined(effort)))
            {
                throw new ArgumentException("Model info has undefined reasoning efforts.", nameof(modelInfo));
            }

            if (efforts.Distinct().Count() != efforts.Length)
            {
                throw new ArgumentException("Model info has duplicate reasoning efforts.", nameof(modelInfo));
            }
        }

        if (!reasoning.IsSupported)
        {
            if (reasoning.CanDisable || reasoning.MinimalReasoning || reasoning.MaxReasoning ||
                efforts?.Any(effort => effort != ReasoningEffort.None) == true)
            {
                throw new ArgumentException($"Model '{modelInfo.Id}' does not support reasoning but advertises reasoning capabilities.", nameof(modelInfo));
            }
        }
        else if (efforts is not null)
        {
            if (reasoning.CanDisable != efforts.Contains(ReasoningEffort.None))
            {
                throw new ArgumentException($"Model '{modelInfo.Id}' has inconsistent CanDisable and supported reasoning efforts.", nameof(modelInfo));
            }

            if (efforts.All(effort => effort == ReasoningEffort.None) &&
                reasoning is { MinimalReasoning: false, MaxReasoning: false })
            {
                throw new ArgumentException("Model info is missing an enabled reasoning effort.", nameof(modelInfo));
            }
        }

        return modelInfo;
    }

    /// <summary>
    /// Validates request reasoning controls and resolves the supported effort, override, and output selection.
    /// </summary>
    public static ReasoningSelection ResolveOptions(IModelInfo modelInfo, ChatOptions? options)
    {
        // SupportedEfforts is publicly mutable; validate the current metadata on each request.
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
            bool supported = reasoning.IsSupported && (effortOverride == "minimal" ? reasoning.MinimalReasoning : reasoning.MaxReasoning);
            if (!supported)
            {
                throw Unsupported(modelInfo, $"reasoning effort override '{effortOverride}'");
            }
        }

        if (!reasoning.IsSupported)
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
                ? reasoning.CanDisable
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
    public static SimulacrumException Unsupported(IModelInfo modelInfo, string setting)
        => new(null, $"Model '{modelInfo.Id}' does not support {setting}.");
}

/// <summary>
/// Contains the validated reasoning effort, effort override, and output selection for a model request.
/// </summary>
/// <param name="Effort">The validated reasoning effort, or null to use the provider default or override.</param>
/// <param name="Override">The validated effort override, when specified.</param>
/// <param name="Output">The requested reasoning output, when specified.</param>
internal readonly record struct ReasoningSelection(ReasoningEffort? Effort, string? Override, ReasoningOutput? Output);
