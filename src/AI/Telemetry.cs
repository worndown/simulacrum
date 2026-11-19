using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Simulacrum.AI
{
    /// <summary>
    /// Central <see cref="ActivitySource"/> and <see cref="Meter"/> for the assembly.
    /// Hosts opt in by listening; there is no opt-out switch in the library.
    /// </summary>
    public static class Telemetry
    {
        /// <summary>
        /// The shared name for the activity source and meter.
        /// </summary>
        public const string Name = "Simulacrum.AI";

        /// <summary>
        /// Activity source for the assembly's spans/traces.
        /// </summary>
        public static readonly ActivitySource ActivitySource = Execution.ToolExecutionTelemetry.ActivitySource;

        /// <summary>
        /// Meter for the assembly's metrics.
        /// </summary>
        public static readonly Meter Meter = Execution.ToolExecutionTelemetry.Meter;

        /// <summary>
        /// Counter of conversation turns completed.
        /// </summary>
        public static readonly Counter<long> TurnsCompleted =
            Meter.CreateCounter<long>("turns.completed", unit: "{turn}", description: "Conversation turns completed.");

        /// <summary>
        /// Counter of model calls made across turns.
        /// </summary>
        public static readonly Counter<long> ModelCalls =
            Meter.CreateCounter<long>("model.calls", unit: "{call}", description: "Model calls made across turns.");

        /// <summary>
        /// Counter of tool calls invoked.
        /// </summary>
        public static readonly Counter<long> ToolCalls =
            Execution.ToolExecutionTelemetry.ToolCalls;

        /// <summary>
        /// Histogram of FTS5 sync duration, in milliseconds.
        /// </summary>
        public static readonly Histogram<double> FtsSyncDuration =
            Meter.CreateHistogram<double>("fts.sync.duration", unit: "ms", description: "FTS5 sync duration.");

        /// <summary>
        /// Histogram of store write duration, in milliseconds.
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
        public const string TagToolName = "tool.name";
    }
}
