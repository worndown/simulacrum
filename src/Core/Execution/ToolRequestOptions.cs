using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Execution;

internal static class ToolRequestOptions
{
    // Snapshot containers, retaining the live functions offered to this particular request.
    internal static ChatOptions? Snapshot(ChatOptions? options)
    {
        if (options is null) return null;
        ChatOptions copy = options.Clone();
        copy.Tools = options.Tools?.ToList();
        copy.StopSequences = options.StopSequences?.ToList();
        copy.AdditionalProperties = options.AdditionalProperties is null ? null : new(options.AdditionalProperties);
        return copy;
    }
}
