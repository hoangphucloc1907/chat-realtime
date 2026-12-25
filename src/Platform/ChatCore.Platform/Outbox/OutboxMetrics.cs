using System.Diagnostics.Metrics;
using ChatCore.Platform.Telemetry;

namespace ChatCore.Platform.Outbox;

/// <summary>Metrics of observability §4 for the outbox.</summary>
internal sealed class OutboxMetrics
{
    private readonly Counter<long> _published;
    private readonly Counter<long> _replayed;
    private readonly Histogram<double> _publishDuration;
    private readonly Histogram<double> _confirmDuration;

    public OutboxMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("ChatCore.Outbox");
        _published = meter.CreateCounter<long>("chat_outbox_published_total");
        _replayed = meter.CreateCounter<long>("chat_outbox_replayed_total");
        _publishDuration = meter.CreateHistogram(
            "chat_outbox_publish_duration_seconds", "s", "One batch: XADD, confirmation and update", null, LatencyBuckets.Advice);
        _confirmDuration = meter.CreateHistogram(
            "chat_outbox_confirm_duration_seconds", "s", "WAIT or WAITAOF for one batch", null, LatencyBuckets.Advice);
        meter.CreateObservableGauge("chat_outbox_unpublished", () => Unpublished);
        meter.CreateObservableGauge("chat_outbox_oldest_age_seconds", () => OldestAge.TotalSeconds, "s");
    }

    // Written by the active relay only; a standby reports 0.
    public long Unpublished { get; set; }

    public TimeSpan OldestAge { get; set; }

    /// <summary>The price of not losing events when Valkey is killed.</summary>
    public void RecordConfirmation(TimeSpan duration) => _confirmDuration.Record(duration.TotalSeconds);

    /// <summary>Events published again after a takeover; ADR-0027 is revisited above 10,000 per takeover.</summary>
    public void CountReplayed(int events) => _replayed.Add(events);

    public void RecordBatch(int events, TimeSpan duration)
    {
        _published.Add(events);
        _publishDuration.Record(duration.TotalSeconds);
    }
}
