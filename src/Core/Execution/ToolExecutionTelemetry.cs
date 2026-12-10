using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Simulacrum.AI.Core.Execution;

/// <summary>
/// Provides the shared activity source, meter, and tool invocation counter.
/// </summary>
internal static class ToolExecutionTelemetry
{
    internal const string Name = "Simulacrum.AI";
    internal const string ToolNameTag = "tool.name";
    internal static readonly ActivitySource ActivitySource = new(Name);
    internal static readonly Meter Meter = new(Name);
    internal static readonly Counter<long> ToolCalls = Meter.CreateCounter<long>("tool.calls", unit: "{call}", description: "Calls dispatched to registered tool functions.");
}
