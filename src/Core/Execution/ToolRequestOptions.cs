using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// Creates request option snapshots while retaining the functions available to the request.
/// </summary>
internal static class ToolRequestOptions
{
    /// <summary>
    /// Copies request option containers while retaining live tool instances, or returns null for null options.
    /// </summary>
    internal static ChatOptions? Snapshot(ChatOptions? options)
    {
        if (options is null)
        {
            return null;
        }

        ChatOptions copy = options.Clone();
        copy.Tools = options.Tools?.ToList();
        copy.StopSequences = options.StopSequences?.ToList();
        copy.AdditionalProperties = options.AdditionalProperties is null
            ? null
            : new AdditionalPropertiesDictionary(options.AdditionalProperties);
        return copy;
    }
}