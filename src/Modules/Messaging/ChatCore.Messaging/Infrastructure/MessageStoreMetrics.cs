using System.Diagnostics.Metrics;
using ChatCore.Platform.Telemetry;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class MessageStoreMetrics
{
    private readonly Histogram<double> _lockWait;

    public MessageStoreMetrics(IMeterFactory meters) =>
        _lockWait = meters.Create("ChatCore.Messaging.Store").CreateHistogram(
            "chat_seq_lock_wait_seconds", "s", "Allocating the seq, including the wait for the row lock", null, LatencyBuckets.Advice);

    /// <summary>ADR-0007 is to be revisited when the 95th percentile exceeds 50 ms.</summary>
    public void RecordLockWait(TimeSpan duration) => _lockWait.Record(duration.TotalSeconds);
}
