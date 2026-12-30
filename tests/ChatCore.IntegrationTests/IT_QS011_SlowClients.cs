using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>
/// STORY-0407, QS-011, FM-03: a client that does not read its socket is disconnected, delays nobody, leaves nothing
/// behind and misses nothing.
/// </summary>
public sealed class IT_QS011_SlowClients(Cluster cluster) : IClassFixture<Cluster>
{
    private const string OpenSockets = "kestrel.active_connections";
    private const string SlowConsumers = "chat_ws_slow_consumer_total";
    private const string Closes = "chat_ws_close_total";

    // With 4 KB each far more than the systems of both sides (StartGateway) and the queue of 64 KiB hold together.
    private const int Messages = 120;

    // The smallest that is allowed.
    private static readonly (string, string) _smallQueue = ("Gateway:SendQueueBytes", "65536");

    /// <summary>
    /// Only a client that reads again within 5 seconds can see 4008. For the other one the connection just ends (1006 in a
    /// browser). Both catch up, and the gateway counts both as slow, once.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Slow_client_is_closed_and_catches_up_and_the_other_one_gets_everything_in_time(bool readsAgain)
    {
        var (sender, slow, normal) = (User.Create(), User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(sender.Id, slow.Id, normal.Id);
        await using var gateway = StartGateway();
        using var metrics = new GaugeReader(gateway, OpenSockets, SlowConsumers, Closes);
        var connections = gateway.Services.GetRequiredService<LocalConnections>();
        await using var slowClient = await RealtimeClient.ConnectSlowAsync(gateway, slow);
        await using var normalClient = await RealtimeClient.ConnectAsync(gateway, normal);
        var connection = connections.Find(slow.DeviceId)!;
        var sentAt = new ConcurrentDictionary<long, long>();
        var receiving = ReceiveAllAsync();
        List<long> seen = [];
        var readingAgain = readsAgain ? ReadOnceClosedAsync() : Task.CompletedTask;

        for (var seq = 1; seq <= Messages; seq++)
        {
            sentAt[seq] = Stopwatch.GetTimestamp();
            using var response = await cluster.SendAsync(sender, conversation, new string('x', 4000));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        var delays = await receiving;
        Assert.True(delays.Max() < TimeSpan.FromSeconds(4), $"The normal client waited {delays.Max()}");
        Assert.Equal(CloseCode.SlowConsumer, connection.ClosedWith);

        await readingAgain;
        if (readsAgain)
        {
            Assert.Equal(4008, slowClient.CloseCode);
        }

        await EventSystem.EventuallyAsync(
            () => Task.FromResult(connections.Total == 1 && metrics.Read(OpenSockets) == 1), "the socket is closed");
        if (!readsAgain)
        {
            await Assert.ThrowsAsync<WebSocketException>(() => ReadToTheEndAsync(slowClient, seen));
            Assert.Null(slowClient.CloseCode);
        }

        Assert.InRange(seen.Count, 0, Messages - 1);
        Assert.Equal((1, 1), (metrics.Read(SlowConsumers), metrics.Read(Closes)));

        // As in realtime-protocol §9: connect, then read what is missing.
        await using var again = await RealtimeClient.ConnectAsync(gateway, slow);
        while (await ReadHistoryAsync(slow, conversation, seen.LastOrDefault()) is { Length: > 0 } page)
        {
            seen.AddRange(page);
        }

        using var last = await cluster.SendAsync(sender, conversation, "last");
        seen.Add(SeqOf((await again.ReceiveAsync()).GetProperty("data").GetProperty("message")));
        Assert.Equal(Enumerable.Range(1, Messages + 1).Select(seq => (long)seq), seen);

        // While the others are still sending: on a busy machine that takes longer than the 5 seconds.
        async Task ReadOnceClosedAsync()
        {
            await EventSystem.EventuallyAsync(
                () => Task.FromResult(connection.ClosedWith is not null), "the slow client is closed");
            await ReadToTheEndAsync(slowClient, seen);
        }

        async Task<List<TimeSpan>> ReceiveAllAsync()
        {
            var delays = new List<TimeSpan>();
            for (var seq = 1; seq <= Messages; seq++)
            {
                var message = (await normalClient.ReceiveAsync()).GetProperty("data").GetProperty("message");
                Assert.Equal(seq, SeqOf(message));
                delays.Add(Stopwatch.GetElapsedTime(sentAt[seq]));
            }

            return delays;
        }
    }

    [Fact]
    public async Task Client_that_is_closed_as_slow_again_and_again_leaves_nothing_behind()
    {
        await using var gateway = StartGateway();
        using var metrics = new GaugeReader(gateway, OpenSockets, SlowConsumers);
        var connections = gateway.Services.GetRequiredService<LocalConnections>();
        var user = User.Create();
        var clients = new List<RealtimeClient>();
        var closed = new List<WeakReference>();
        for (var round = 0; round < 20; round++)
        {
            clients.Add(await RealtimeClient.ConnectSlowAsync(gateway, user));
            closed.Add(FillQueue(connections, user));
        }

        // Nobody reads, so every connection ends when its 5 seconds are over.
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(connections.Total == 0 && metrics.Read(OpenSockets) == 0), "all sockets are closed");

        Assert.Equal(20, metrics.Read(SlowConsumers));
        Assert.Equal(0, connections.Count);
        var valkey = gateway.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        Assert.False(await valkey.HashExistsAsync(GatewayKeys.Routes(user.Id), $"{user.DeviceId}"));
        await EventSystem.EventuallyAsync(
            () =>
            {
                GC.Collect();
                return Task.FromResult(closed.All(connection => !connection.IsAlive));
            },
            "the memory of the connections is free");
        foreach (var client in clients)
        {
            await client.DisposeAsync();
        }
    }

    /// <summary>
    /// With a small, fixed send buffer. Linux otherwise lets it grow to 4 MiB, so all messages of a test would fit into the
    /// system and the queue would never fill.
    /// </summary>
    private RoleHost StartGateway() => cluster.Start(
        "gateway",
        services => services.Configure<SocketTransportOptions>(options => options.CreateBoundListenSocket = endpoint =>
        {
            var socket = SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
            socket.SendBufferSize = 16 * 1024; // Accepted sockets inherit it.
            return socket;
        }),
        _smallQueue);

    // Not inlined, or the variable of the caller would keep the connection alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference FillQueue(LocalConnections connections, User user)
    {
        var connection = connections.Find(user.DeviceId)!;
        while (connection.TrySend(new byte[16 * 1024]))
        {
        }

        Assert.Equal(CloseCode.SlowConsumer, connection.ClosedWith);
        Assert.InRange(connection.Pending.Frames, 0, 1); // The queue does not wait for the 5 seconds.
        return new WeakReference(connection);
    }

    private static async Task ReadToTheEndAsync(RealtimeClient client, List<long> seen)
    {
        while (await client.TryReceiveAsync() is { } frame)
        {
            seen.Add(SeqOf(frame.GetProperty("data").GetProperty("message")));
        }
    }

    private async Task<long[]> ReadHistoryAsync(User reader, Guid conversation, long after)
    {
        using var response = await cluster.GetAsync(
            reader, $"/v1/conversations/{conversation}/messages?after_seq={after}&limit=100");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken),
            cancellationToken: TestContext.Current.CancellationToken);
        return [.. body.RootElement.GetProperty("items").EnumerateArray().Select(SeqOf)];
    }

    private static long SeqOf(JsonElement message) => message.GetProperty("seq").GetInt64();
}
