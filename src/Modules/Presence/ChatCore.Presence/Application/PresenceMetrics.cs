using System.Diagnostics.Metrics;

namespace ChatCore.Presence.Application;

/// <summary>Metrics of observability §4 for presence. No labels: nothing here says anything about a person.</summary>
internal sealed class PresenceMetrics
{
    public const string Name = "ChatCore.Presence";
    private readonly Counter<long> _publishes;
    private readonly Counter<long> _frames;
    private int _subscriptions;

    public PresenceMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(Name);
        _publishes = meter.CreateCounter<long>("chat_presence_publishes_total");
        _frames = meter.CreateCounter<long>("chat_presence_frames_total");
        meter.CreateObservableGauge("chat_presence_subscriptions", () => (long)Volatile.Read(ref _subscriptions));
    }

    public void CountPublishes(int count) => _publishes.Add(count);

    public void CountFrame() => _frames.Add(1);

    /// <summary>The people that somebody at this gateway has on screen.</summary>
    public void SetSubscriptions(int count) => Volatile.Write(ref _subscriptions, count);
}
