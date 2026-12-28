using Microsoft.Extensions.AI;

namespace Simulacrum.AI.Core;

/// <summary>
/// Collects function calls from streaming response updates for manual handling.
/// </summary>
/// <remarks>
/// Use one accumulator per streaming request. This type is not thread-safe and does not
/// invoke tools, reconstruct partial JSON arguments, merge calls, or track stream completion.
/// Calls retain their original objects and metadata, including error and informational flags.
/// Execute selected calls only after successfully enumerating the full stream; discard the
/// accumulator if the stream fails or is cancelled.
/// </remarks>
public sealed class StreamingFunctionCallAccumulator
{
    private readonly List<FunctionCallContent> calls = [];

    /// <summary>
    /// Initializes an empty accumulator.
    /// </summary>
    public StreamingFunctionCallAccumulator()
    {
        this.Calls = this.calls.AsReadOnly();
    }

    /// <summary>
    /// Gets a cached read-only live view of the original calls in arrival order, including duplicates.
    /// </summary>
    public IReadOnlyList<FunctionCallContent> Calls { get; }

    /// <summary>
    /// Appends every function call in an update, ignoring other content and update metadata.
    /// </summary>
    /// <param name="update">The streaming response update to inspect.</param>
    /// <exception cref="ArgumentNullException"><paramref name="update"/> is null.</exception>
    public void Add(ChatResponseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        foreach (AIContent content in update.Contents)
        {
            if (content is FunctionCallContent call)
            {
                this.calls.Add(call);
            }
        }
    }
}
