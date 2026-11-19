using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Simulacrum.AI.Execution;

// Core owns the shared instruments; AI's existing public Telemetry fields alias these instances.
internal static class ToolExecutionTelemetry
{
    internal static readonly ActivitySource ActivitySource = new("Simulacrum.AI");
    internal static readonly Meter Meter = new("Simulacrum.AI");
    internal static readonly Counter<long> ToolCalls = Meter.CreateCounter<long>("tool.calls", unit: "{call}", description: "Tool calls invoked.");
}
