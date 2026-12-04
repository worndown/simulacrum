using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// Provides the shared activity source, meter, and tool invocation counter.
/// </summary>
internal static class ToolExecutionTelemetry
{
    internal static readonly ActivitySource ActivitySource = new("Simulacrum.AI");
    internal static readonly Meter Meter = new("Simulacrum.AI");
    internal static readonly Counter<long> ToolCalls = Meter.CreateCounter<long>("tool.calls", unit: "{call}", description: "Tool calls invoked.");
}