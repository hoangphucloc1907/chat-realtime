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
        using var viewers = Create(cache, new Bus(), meters);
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

    /// <summary>Above 80% of the queue the connection does not take the frame, and nobody else tells the client.</summary>
    [Fact]
    public async Task Status_that_the_connection_did_not_take_is_sent_again()
    {
        var cache = new FakeVisibilityCache { Answer = person => new PersonStatus(person, "online", null) };
        using var meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
        using var viewers = Create(cache, new Bus(), meters);
        await viewers.StartAsync(Token);
        var (attempts, isFull) = (0, true);
        viewers.Watch(Cluster.NewId(), Cluster.NewId(), [Cluster.NewId()], _ =>
        {
            Interlocked.Increment(ref attempts);
            return !Volatile.Read(ref isFull);
        });
        await WaitAsync(() => Volatile.Read(ref attempts) >= 2);

        Volatile.Write(ref isFull, false);
        var refused = Volatile.Read(ref attempts);
        await WaitAsync(() => Volatile.Read(ref attempts) > refused);
        var taken = Volatile.Read(ref attempts);
        await Task.Delay(800, Token); // Two looks at everything.
        await viewers.StopAsync(Token);

        Assert.InRange(Volatile.Read(ref attempts), taken, refused + 2); // Once it is there, it is not sent any more.
    }

    [Fact]
    public async Task Channel_whose_subscription_failed_is_subscribed_again()
    {
        var bob = Cluster.NewId();
        var cache = new FakeVisibilityCache { Answer = person => new PersonStatus(person, "online", null) };
        var bus = new Bus { Failures = 2 };
        using var meters = new ServiceCollection().AddMetrics().BuildServiceProvider();
        using var viewers = Create(cache, bus, meters);
        await viewers.StartAsync(Token);
        viewers.Watch(Cluster.NewId(), Cluster.NewId(), [bob], _ => true);

        await WaitAsync(() => bus.Channels.ContainsKey($"ch:presence:{bob}"));
        await viewers.StopAsync(Token);

        Assert.Equal(0, bus.Failures);
    }

    private static PresenceViewers Create(IVisibilityCache cache, IEphemeralBus bus, IServiceProvider meters) => new(
        cache,
        bus,
        new PresenceMetrics(meters.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
        new FastClock(),
        NullLogger<PresenceViewers>.Instance);

    private static async Task WaitAsync(Func<bool> isTrue)
    {
        for (var attempt = 0; attempt < 200 && !isTrue(); attempt++)
        {
            await Task.Delay(10, Token);
        }

        Assert.True(isTrue());
    }

    /// <summary>Takes subscriptions, and refuses the first ones to people.</summary>
    private sealed class Bus : IEphemeralBus
    {
        private int _failures;

        public int Failures { get => Volatile.Read(ref _failures); init => _failures = value; }

        public ConcurrentDictionary<string, Action<string>> Channels { get; } = new();

        public Task SubscribeAsync(string channel, Action<string> receive)
        {
            if (channel != "ch:presence-acl" && Failures > 0)
            {
                Interlocked.Decrement(ref _failures);
                return Task.FromException(new TimeoutException("Valkey is away"));
            }

            Channels[channel] = receive;
            return Task.CompletedTask;
        }

        public Task UnsubscribeAsync(string channel) => Task.CompletedTask;
    }
}
