using System.Diagnostics.Metrics;
using ChatCore.Platform.Telemetry;

namespace ChatCore.Messaging.Application;

/// <summary>Metrics of observability §4 for receipts, in the worker.</summary>
internal sealed class ReceiptMetrics
{
    private readonly Histogram<double> _lag;
    private readonly Histogram<int> _batchSize;

    public ReceiptMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(MessagingMetrics.Name);
        _lag = meter.CreateHistogram(
            "chat_receipts_apply_lag_seconds", "s", description: null, tags: null, LatencyBuckets.Advice);
        _batchSize = meter.CreateHistogram(
            "chat_receipts_batch_size",
            unit: null,
            description: null,
            tags: null,
            new InstrumentAdvice<int> { HistogramBucketBoundaries = [1, 2, 5, 10, 25, 50, 100, 250, 500] });
    }

    /// <summary>From the report of the client until its pointers are stored and told.</summary>
    public void RecordLag(TimeSpan lag) => _lag.Record(Math.Max(lag.TotalSeconds, 0));

    public void RecordBatch(int size) => _batchSize.Record(size);
}
