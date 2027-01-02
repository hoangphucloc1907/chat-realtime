using System.Diagnostics.Metrics;
using ChatCore.Notification.Application.Ports;
using ChatCore.Platform.Telemetry;

namespace ChatCore.Notification.Application;

internal sealed class NotificationMetrics
{
    private readonly Counter<long> _unknownFields;
    private readonly Counter<long> _sent;
    private readonly Counter<long> _coalesced;
    private readonly Histogram<double> _queueDelay;

    public NotificationMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("ChatCore.Notification");
        _unknownFields = meter.CreateCounter<long>("chat_api_unknown_fields_total");
        _sent = meter.CreateCounter<long>("chat_push_sent_total");
        _coalesced = meter.CreateCounter<long>("chat_push_coalesced_total");
        _queueDelay = meter.CreateHistogram("chat_push_queue_delay_seconds", "s", advice: LatencyBuckets.Advice);
    }

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }

    /// <summary>One request to a push service. <see cref="PushOutcome.Busy"/> is none.</summary>
    public void CountResult(PushOutcome outcome) => _sent.Add(1, new KeyValuePair<string, object?>("result", outcome switch
    {
        PushOutcome.Sent => "sent",
        PushOutcome.Gone => "gone",
        PushOutcome.Unauthorized => "unauthorized",
        PushOutcome.RateLimited => "rate_limited",
        PushOutcome.Rejected => "rejected",
        PushOutcome.Failed => "failed",
        PushOutcome.NotAllowed => "not_allowed",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    }));

    /// <summary>One notification stands for this many messages.</summary>
    public void CountGrouped(int messages) => _coalesced.Add(Math.Max(0, messages - 1));

    /// <summary>How long after its time somebody was looked at (QS-020). The waiting of BR-020 is not in it.</summary>
    public void RecordQueueDelay(TimeSpan late) => _queueDelay.Record(Math.Max(0, late.TotalSeconds));
}
