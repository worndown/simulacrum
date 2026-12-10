using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Simulacrum.AI.Core.Tests.Utilities;

internal sealed class ConversationTelemetryListener : IDisposable
{
    private readonly Activity root = new Activity(nameof(ConversationTelemetryListener)).SetIdFormat(ActivityIdFormat.W3C).Start();
    private readonly ActivityListener activities;
    private readonly MeterListener meter = new();

    internal ConversationTelemetryListener()
    {
        this.activities = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Telemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == this.root.TraceId && activity.OperationName is "Conversation.Turn" or "Conversation.Turn.Commit")
                {
                    this.Turns.Add(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(this.activities);

        this.meter.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == Telemetry.Name && instrument.Name is "turns.completed" or "model.calls")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        this.meter.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (Activity.Current?.TraceId == this.root.TraceId)
            {
                (instrument.Name == "turns.completed" ? this.CompletedTurns : this.ModelCalls).Add(value);
            }
        });
        this.meter.Start();
    }

    internal List<Activity> Turns { get; } = [];
    internal List<long> CompletedTurns { get; } = [];
    internal List<long> ModelCalls { get; } = [];

    public void Dispose()
    {
        this.meter.Dispose();
        this.activities.Dispose();
        this.root.Dispose();
    }
}
