using System.Diagnostics.Metrics;

namespace ChatCore.Presence.Application;

/// <summary>Metrics of observability §4 for presence. No labels: nothing here says anything about a person.</summary>
internal sealed class PresenceMetrics
{
    public const string Name = "ChatCore.Presence";
    private readonly Counter<long> _publishes;

    public PresenceMetrics(IMeterFactory meters) =>
        _publishes = meters.Create(Name).CreateCounter<long>("chat_presence_publishes_total");

    public void CountPublishes(int count) => _publishes.Add(count);
}
