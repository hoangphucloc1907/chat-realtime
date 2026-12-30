using System.Diagnostics;
using System.Diagnostics.Metrics;
using ChatCore.Platform.Telemetry;
using ChatCore.Realtime.Application.Ports;

namespace ChatCore.Realtime.Application;

/// <summary>Metrics of observability §4 for connections and delivery.</summary>
internal sealed class RealtimeMetrics : IStreamLag
{
    public const string Name = "ChatCore.Realtime";
    public static readonly ActivitySource Activities = new(Name);
    private readonly Counter<long> _connects;
    private readonly Counter<long> _closes;
    private readonly Counter<long> _slowConsumers;
    private readonly Histogram<int> _queueDepth;
    private readonly Counter<long> _framesSent;
    private readonly Counter<long> _framesRefused;
    private readonly Counter<long> _resyncs;
    private readonly Histogram<double> _deliveryLatency;
    private double _streamLag;

    public RealtimeMetrics(IMeterFactory meters, LocalConnections connections)
    {
        var meter = meters.Create(Name);
        meter.CreateObservableGauge("chat_ws_connections", () => connections.Count);
        _connects = meter.CreateCounter<long>("chat_ws_connect_total");
        _closes = meter.CreateCounter<long>("chat_ws_close_total");
        _slowConsumers = meter.CreateCounter<long>("chat_ws_slow_consumer_total");
        // The last two bounds: 80% and all of the default of Gateway__SendQueueFrames.
        _queueDepth = meter.CreateHistogram(
            "chat_ws_send_queue_depth",
            unit: null,
            "Frames that wait for a client, measured whenever one is added",
            tags: null,
            new InstrumentAdvice<int> { HistogramBucketBoundaries = [1, 2, 5, 10, 25, 50, 100, 250, 500, 800, 1000] });
        _framesSent = meter.CreateCounter<long>("chat_frames_sent_total");
        _framesRefused = meter.CreateCounter<long>("chat_ws_frames_refused_total");
        _resyncs = meter.CreateCounter<long>("chat_gateway_resync_total");
        meter.CreateObservableGauge("chat_gateway_stream_lag_seconds", () => Volatile.Read(ref _streamLag), "s");
        _deliveryLatency = meter.CreateHistogram(
            "chat_delivery_latency_seconds", "s", description: null, tags: null, LatencyBuckets.Advice);
    }

    public void CountConnect(string result) => _connects.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountClose(CloseCode code)
    {
        _closes.Add(1, new KeyValuePair<string, object?>("code", (int)code));
        if (code is CloseCode.SlowConsumer)
        {
            _slowConsumers.Add(1);
        }
    }

    public void RecordQueueDepth(int frames) => _queueDepth.Record(frames);

    public void CountRefusedFrame() => _framesRefused.Add(1);

    public void CountResync(string reason) => _resyncs.Add(1, new KeyValuePair<string, object?>("reason", reason));

    void IStreamLag.Set(TimeSpan lag) => Volatile.Write(ref _streamLag, Math.Max(lag.TotalSeconds, 0));

    public void CountSentFrames(int count) => _framesSent.Add(count);

    public void RecordDelivery(TimeSpan latency) => _deliveryLatency.Record(latency.TotalSeconds);
}
