using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Extensions;

/// <summary>
/// Provides extension members for additional per-request reasoning controls.
/// </summary>
public static class ChatOptionsExtensions
{
    private const string ReasoningEffortOverrideKey = "reasoning.effort.override";

    extension(ChatOptions options)
    {
        /// <summary>
        /// Intended to carry 'minimal' and 'max' reasoning effort levels currently
        /// not present in the `Microsoft.Extensions.AI.ReasoningEffort` enum.
        /// A supported override takes precedence over Reasoning.Effort. Null or empty means no override.
        /// </summary>
        public string? ReasoningEffortOverride
        {
            get => ChatOptionsExtensions.GetProperty<string>(options, ReasoningEffortOverrideKey);
            set => ChatOptionsExtensions.SetProperty(options, ReasoningEffortOverrideKey, value);
        }
    }

    /// <summary>
    /// Retrieves a typed additional option value, returning its default when absent and rejecting an unexpected value type.
    /// </summary>
    private static T? GetProperty<T>(ChatOptions options, string key)
    {
        if (options.AdditionalProperties is null ||
            !options.AdditionalProperties.TryGetValue(key, out object? value) ||
            value is null)
        {
            return default;
        }

        if (value is T result)
        {
            return result;
        }

        throw new ArgumentException($"Unexpected value type of the '{key}' property: {value.GetType().Name}. Expected {typeof(T).Name}.");
    }

    /// <summary>
    /// Sets an additional option value, creating the properties dictionary when necessary.
    /// </summary>
    private static void SetProperty<T>(ChatOptions options, string key, T value)
    {
        options.AdditionalProperties ??= new AdditionalPropertiesDictionary();
        options.AdditionalProperties[key] = value;
    }
}
