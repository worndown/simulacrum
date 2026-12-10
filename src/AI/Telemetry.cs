using System.Diagnostics;
using System.Diagnostics.Metrics;
using Simulacrum.AI.Core.Execution;

namespace Simulacrum.AI;

/// <summary>
/// Shared <see cref="ActivitySource"/> and <see cref="Meter"/> for conversation turns and tool execution.
/// </summary>
public static class Telemetry
{
    /// <summary>
    /// Subscription key for the activity source and meter. Hosts can subscribe by this name before
    /// the library initializes either object.
    /// </summary>
    public const string Name = ToolExecutionTelemetry.Name;

    /// <summary>
    /// Activity source for the assembly's spans/traces.
    /// </summary>
    public static readonly ActivitySource ActivitySource = ToolExecutionTelemetry.ActivitySource;

    /// <summary>
    /// Meter for the assembly's metrics.
    /// </summary>
    public static readonly Meter Meter = ToolExecutionTelemetry.Meter;

    /// <summary>
    /// Counter of conversation turns with confirmed history writes, including turns with subsequent usage errors.
    /// </summary>
    public static readonly Counter<long> TurnsCompleted =
        Meter.CreateCounter<long>("turns.completed", unit: "{turn}", description: "Conversation turns with confirmed history writes.");

    /// <summary>
    /// Counter of model responses returned on completed conversation turns. Measures model round trips per turn.
    /// </summary>
    public static readonly Counter<long> ModelCalls =
        Meter.CreateCounter<long>("model.calls", unit: "{call}", description: "Model responses returned on completed conversation turns.");

    /// <summary>
    /// Counter of calls dispatched to registered tool functions, including functions that throw or cancel.
    /// </summary>
    public static readonly Counter<long> ToolCalls =
        ToolExecutionTelemetry.ToolCalls;

    /// <summary>
    /// Unused legacy FTS5 sync duration histogram in milliseconds, retained for compatibility.
    /// </summary>
    public static readonly Histogram<double> FtsSyncDuration =
        Meter.CreateHistogram<double>("fts.sync.duration", unit: "ms", description: "FTS5 sync duration.");

    /// <summary>
    /// Unused legacy store write duration histogram in milliseconds, retained for compatibility.
    /// </summary>
    public static readonly Histogram<double> StoreWriteDuration =
        Meter.CreateHistogram<double>("store.write.duration", unit: "ms", description: "Store write duration.");

    // Tag keys (shared so span/metric tags stay consistent).

    /// <summary>
    /// Tag key for the conversation ID.
    /// </summary>
    public const string TagConversationId = "conversation.id";

    /// <summary>
    /// Tag key for the turn ID.
    /// </summary>
    public const string TagTurnId = "turn.id";

    /// <summary>
    /// Tag key for the provider name.
    /// </summary>
    public const string TagProvider = "provider";

    /// <summary>
    /// Tag key for the model ID.
    /// </summary>
    public const string TagModelId = "model.id";

    /// <summary>
    /// Tag key for the tool name.
    /// </summary>
    public const string TagToolName = ToolExecutionTelemetry.ToolNameTag;
}
