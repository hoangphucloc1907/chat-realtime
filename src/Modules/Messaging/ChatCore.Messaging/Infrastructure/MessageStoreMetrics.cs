using System.Diagnostics.Metrics;
using ChatCore.Platform.Telemetry;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class MessageStoreMetrics
{
    private readonly Histogram<double> _lockWait;
    private readonly Counter<long> _memberLists;
    private readonly Counter<long> _entries;

    public MessageStoreMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("ChatCore.Messaging.Store");
        _lockWait = meter.CreateHistogram(
            "chat_seq_lock_wait_seconds", "s", "Allocating the seq, including the wait for the row lock", null, LatencyBuckets.Advice);
        _memberLists = meter.CreateCounter<long>("chat_fanout_member_lists_total");
        _entries = meter.CreateCounter<long>("chat_fanout_xadd_total");
    }

    /// <summary>ADR-0007 is to be revisited when the 95th percentile exceeds 50 ms.</summary>
    public void RecordLockWait(TimeSpan duration) => _lockWait.Record(duration.TotalSeconds);

    /// <param name="source"><c>cache</c>, or <c>database</c> when the cached list was missing or of another version.</param>
    public void CountMemberList(string source) =>
        _memberLists.Add(1, new KeyValuePair<string, object?>("source", source));

    /// <summary>Grows with the number of gateways, not with the number of devices (ADR-0005 §2).</summary>
    public void CountEntries(int entries, int gateways) => _entries.Add(
        entries, new KeyValuePair<string, object?>("gateways", gateways switch { <= 2 => $"{gateways}", <= 5 => "3-5", _ => "6+" }));
}
