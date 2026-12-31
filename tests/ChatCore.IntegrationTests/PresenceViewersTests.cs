using System.Collections.Concurrent;
using ChatCore.Presence.Application;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatCore.IntegrationTests;

/// <summary>What a viewer is told while nobody can answer (message-flows F08).</summary>
public sealed class PresenceViewersTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // A new list, after which the client still shows what it knew.
    public async Task Old_status_does_not_stay_when_nothing_can_be_found_out_any_more(bool hasNewList)
    {
        var (viewer, connection, bob) = (Cluster.NewId(), Cluster.NewId(), Cluster.NewId());
        var cache = new FakeVisibilityCache { Answer = person => new PersonStatus(person, "online", null) };
        using var meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
        using var viewers = new PresenceViewers(
            cache,
            new SilentBus(),
            new PresenceMetrics(meters.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
            new FastClock(),
            NullLogger<PresenceViewers>.Instance);
        await viewers.StartAsync(Token);
        var told = new ConcurrentQueue<string>();
        Watch();
        await WaitAsync(() => told.LastOrDefault() == "online");

        cache.Answer = _ => null;
        if (hasNewList)
        {
            Watch();
        }

        await WaitAsync(() => told.LastOrDefault() == "hidden");
        cache.Answer = person => new PersonStatus(person, "online", null);
        await WaitAsync(() => told.LastOrDefault() == "online");
        await viewers.StopAsync(Token);

        void Watch() => viewers.Watch(viewer, connection, [bob], status =>
        {
            told.Enqueue(status.Status);
            return true;
        });
    }

    private static async Task WaitAsync(Func<bool> isTrue)
    {
        for (var attempt = 0; attempt < 200 && !isTrue(); attempt++)
        {
            await Task.Delay(10, Token);
        }

        Assert.True(isTrue());
    }

    private sealed class SilentBus : IEphemeralBus
    {
        public Task SubscribeAsync(string channel, Action<string> receive) => Task.CompletedTask;

        public Task UnsubscribeAsync(string channel) => Task.CompletedTask;
    }
}
