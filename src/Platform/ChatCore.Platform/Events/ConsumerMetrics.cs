using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ChatCore.Platform.Events;

/// <summary>Metrics of observability §4 for consumers.</summary>
internal sealed class ConsumerMetrics
{
    public const string Name = "ChatCore.Events";
    public static readonly ActivitySource Activities = new(Name);
    private readonly Counter<long> _errors;
    private readonly Counter<long> _lost;
    private readonly ConcurrentDictionary<string, (long Lag, long DeadLetters)> _state = new();

    public ConsumerMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(Name);
        _errors = meter.CreateCounter<long>("chat_consumer_errors_total");
        _lost = meter.CreateCounter<long>("chat_consumer_lost_total");
        meter.CreateObservableGauge("chat_consumer_lag", () => Measure(state => state.Lag));
        meter.CreateObservableGauge("chat_dlq_size", () => Measure(state => state.DeadLetters));
    }

    public void CountError(string group) => _errors.Add(1, new KeyValuePair<string, object?>("group", group));

    /// <summary>Events that were deleted after 7 days although the group had not confirmed them (ADR-0032).</summary>
    public void CountLost(string stream, string group, long events) => _lost.Add(
        events, new KeyValuePair<string, object?>("stream", stream), new KeyValuePair<string, object?>("group", group));

    public void SetState(string group, long lag, long deadLetters) => _state[group] = (lag, deadLetters);

    private IEnumerable<Measurement<long>> Measure(Func<(long Lag, long DeadLetters), long> select) =>
        _state.Select(state =>
            new Measurement<long>(select(state.Value), new KeyValuePair<string, object?>("group", state.Key)));
}
