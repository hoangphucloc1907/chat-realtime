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
    private readonly Counter<long> _unknownFields;
    private readonly Counter<long> _repairs;
    private readonly Histogram<double> _fanoutDuration;

    public MessagingMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(Name);
        _sends = meter.CreateCounter<long>("chat_send_total");
        _dropped = meter.CreateCounter<long>("chat_after_persist_failed_total");
        _unknownFields = meter.CreateCounter<long>("chat_api_unknown_fields_total");
        _repairs = meter.CreateCounter<long>("chat_fanout_repair_total");
        _fanoutDuration = meter.CreateHistogram(
            "chat_fanout_duration_seconds", "s", description: null, tags: null, LatencyBuckets.Advice);
    }

    public void CountSend(string result) => _sends.Add(1, new KeyValuePair<string, object?>("result", result));

    /// <summary>A stored message for which an after_persist hook did not do its work.</summary>
    public void CountDropped(string hook, string reason) => _dropped.Add(
        1, new KeyValuePair<string, object?>("hook", hook), new KeyValuePair<string, object?>("reason", reason));

    /// <summary>What the repair has done about a message: a value of <c>FanoutRepair</c>.</summary>
    public void CountRepair(string result) => _repairs.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }

    public void RecordFanout(TimeSpan duration) => _fanoutDuration.Record(duration.TotalSeconds);
}
