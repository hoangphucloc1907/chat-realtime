using System.Diagnostics;
using System.Diagnostics.Metrics;
using ChatCore.Platform.Telemetry;

namespace ChatCore.Messaging.Application;

/// <summary>Metrics of observability §4 for sending and fan-out.</summary>
internal sealed class MessagingMetrics
{
    public const string Name = "ChatCore.Messaging";
    public static readonly ActivitySource Activities = new(Name);
    private readonly Counter<long> _sends;
    private readonly Counter<long> _dropped;
    private readonly Histogram<double> _fanoutDuration;

    public MessagingMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(Name);
        _sends = meter.CreateCounter<long>("chat_send_total");
        _dropped = meter.CreateCounter<long>("chat_fanout_failed_total");
        _fanoutDuration = meter.CreateHistogram(
            "chat_fanout_duration_seconds", "s", description: null, tags: null, LatencyBuckets.Advice);
    }

    public void CountSend(string result) => _sends.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountFailedFanout(string reason) =>
        _dropped.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public void RecordFanout(TimeSpan duration) => _fanoutDuration.Record(duration.TotalSeconds);
}
