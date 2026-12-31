using System.Collections.Concurrent;
using ChatCore.Presence.Application;
using ChatCore.Presence.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatCore.IntegrationTests;

/// <summary>A clock that runs a hundred times as fast, for loops that wait for seconds or minutes.</summary>
internal sealed class FastClock : TimeProvider
{
    private const int Speed = 100;
    private readonly DateTimeOffset _start = System.GetUtcNow();
    private readonly long _started = System.GetTimestamp();

    public TimeSpan Elapsed => System.GetElapsedTime(_started) * Speed;

    public override DateTimeOffset GetUtcNow() => _start + Elapsed;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Elapsed.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, Shorten(dueTime), Shorten(period));

    private static TimeSpan Shorten(TimeSpan time) => time == Timeout.InfiniteTimeSpan ? time : time / Speed;
}

/// <summary>What the gateway does around an interruption of Valkey (message-flows F08).</summary>
public sealed class PresenceTrackerTests
{
    /// <summary>
    /// The connections of other gateways have run out as well, and those may need up to a minute to come back: whoever
    /// is first must not send everybody offline.
    /// </summary>
    [Theory]
    [InlineData(10, 3, 30)]
    [InlineData(120, 55, 100)]
    public async Task After_an_interruption_the_others_get_the_time_they_need(int outage, int earliest, int latest)
    {
        var clock = new FastClock();
        var store = new InterruptedStore(clock, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20 + outage));
        using var meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
        using var tracker = ActivatorUtilities.CreateInstance<PresenceTracker>(
            meters,
            store,
            new PresenceMetrics(meters.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
            clock,
            NullLogger<PresenceTracker>.Instance);
        await tracker.StartAsync(TestContext.Current.CancellationToken);
        tracker.Seen(Cluster.NewId(), Cluster.NewId());

        await Task.Delay(TimeSpan.FromSeconds(20 + outage + 110) / 100, TestContext.Current.CancellationToken);
        await tracker.StopAsync(TestContext.Current.CancellationToken);

        var back = 20 + outage;
        Assert.Contains(store.Settled, at => at < 20);
        var first = store.Settled.Where(at => at >= back).Min() - back;
        Assert.InRange(first, earliest, latest);
        Assert.Contains(store.Seen, at => at >= back && at < back + first); // First its own connections.
    }

    private sealed class InterruptedStore(FastClock clock, TimeSpan from, TimeSpan until) : IPresenceStore
    {
        public ConcurrentBag<double> Settled { get; } = [];

        public ConcurrentBag<double> Seen { get; } = [];

        public Task<bool> SeeAsync(Guid userId, Guid connectionId, DateTimeOffset now) => NoteAsync(Seen, false);

        public Task CloseAsync(Guid userId, Guid connectionId, DateTimeOffset now) => Task.CompletedTask;

        public Task<Sweep> SettleDueAsync(DateTimeOffset now) => NoteAsync(Settled, new Sweep(0, IsComplete: true, null));

        public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadUnsavedAsync(int count) =>
            throw new NotSupportedException();

        public Task RemoveUnsavedAsync(IReadOnlyDictionary<Guid, DateTimeOffset> saved) => throw new NotSupportedException();

        private Task<T> NoteAsync<T>(ConcurrentBag<double> times, T answer)
        {
            var now = clock.Elapsed;
            if (now >= from && now < until)
            {
                return Task.FromException<T>(new TimeoutException("Valkey is away"));
            }

            times.Add(now.TotalSeconds);
            return Task.FromResult(answer);
        }
    }
}
