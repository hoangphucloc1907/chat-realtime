using System.Diagnostics;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0009: the blocking stream read has its own connection and delays no other command.</summary>
public sealed class BlockingReadTests(Cluster cluster, ValkeyFixture valkey, PostgreSqlFixture postgreSql) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Command_on_the_shared_connection_is_not_delayed_while_the_read_is_blocked()
    {
        await using var admin = await valkey.ConnectAsync();
        var server = admin.GetServers().Single();
        var shared = cluster.Gateway1.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var slowest = TimeSpan.Zero;
        var measured = 0;

        for (var attempt = 0; attempt < 500 && measured < 100; attempt++)
        {
            // Measure only at moments when the server itself reports a client that is blocked in a read.
            var blocked = (await server.ClientListAsync())
                .Any(client => client.Name == "gateway-inbox" && client.Flags.HasFlag(ClientFlags.Blocked));
            if (!blocked)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
                continue;
            }

            var watch = Stopwatch.StartNew();
            await shared.PingAsync();
            slowest = watch.Elapsed > slowest ? watch.Elapsed : slowest;
            measured++;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"Slowest of {measured} commands: {slowest.TotalMilliseconds:F1} ms");
        Assert.Equal(100, measured);
        // The read blocks for 2 s; a command that had to wait for it would take a good part of that.
        Assert.InRange(slowest, TimeSpan.Zero, TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task Command_that_shares_the_connection_with_a_blocked_read_is_delayed()
    {
        // The reason for the separate connection; if this ever fails, the client library has changed.
        await using var connection = await valkey.ConnectAsync();
        var database = connection.GetDatabase();
        var read = database.ExecuteAsync("XREAD", "BLOCK", 1000, "STREAMS", "check:empty", "0-0");
        var watch = Stopwatch.StartNew();

        await database.PingAsync();

        Assert.InRange(watch.Elapsed, TimeSpan.FromMilliseconds(700), TimeSpan.FromSeconds(5));
        await read;
    }

    [Fact]
    public async Task Reading_continues_after_the_last_entry_when_the_connection_was_lost()
    {
        // A server of its own: the clients of other tests would be told to sync.
        await using var server = new ValkeyServer();
        await server.InitializeAsync();
        await using var system = new TestSystem(postgreSql, server);
        await system.InitializeAsync();
        await using var admin = await server.ConnectAsync();
        var user = User.Create();
        var conversation = await system.CreateConversationAsync(user.Id);
        await using var client = await RealtimeClient.ConnectAsync(system.Gateway1, user);
        var sender = user.OnAnotherDevice();
        (await system.SendAsync(sender, conversation, "1")).Dispose();
        Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(client, 1));

        foreach (var reader in (await admin.GetServers().Single().ClientListAsync()).Where(c => c.Name == "gateway-inbox"))
        {
            await admin.GetServers().Single().ClientKillAsync(reader.Id);
        }

        for (var text = 2; text <= 10; text++)
        {
            (await system.SendAsync(sender, conversation, $"{text}")).Dispose();
        }

        Assert.Equal(
            Enumerable.Range(2, 9).Select(seq => (long)seq),
            await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(client, 9));
    }

    [Fact]
    public async Task Late_removal_of_an_old_connection_keeps_the_route_of_the_new_one()
    {
        var registry = cluster.Gateway1.Services.GetRequiredService<IConnectionRegistry>();
        var (user, old, current) = (User.Create(), Cluster.NewId(), Cluster.NewId());
        await registry.RegisterAsync(user.Id, user.DeviceId, old);
        await registry.RegisterAsync(user.Id, user.DeviceId, current);

        await registry.RemoveAsync(user.Id, user.DeviceId, old);

        await using var connection = await valkey.ConnectAsync();
        Assert.True(await connection.GetDatabase().HashExistsAsync(GatewayKeys.Routes(user.Id), $"{user.DeviceId}"));
        await registry.RemoveAsync(user.Id, user.DeviceId, current);
        Assert.False(await connection.GetDatabase().HashExistsAsync(GatewayKeys.Routes(user.Id), $"{user.DeviceId}"));
    }

    [Fact]
    public async Task Frame_for_a_gateway_that_has_just_stopped_does_not_bring_its_stream_back()
    {
        var gateway = cluster.Start("gateway");
        var id = gateway.Services.GetRequiredService<GatewayIdentity>().Id;
        await using var connection = await valkey.ConnectAsync();
        var database = connection.GetDatabase();
        Assert.NotNull(await database.KeyTimeToLiveAsync(GatewayKeys.Stream(id)));
        await gateway.DisposeAsync();
        // The api has seen the gateway alive just before it stopped.
        await database.StringSetAsync(GatewayKeys.Alive(id), "1", TimeSpan.FromSeconds(20));
        var user = User.Create();
        var conversation = await cluster.CreateConversationAsync(user.Id);
        await database.HashSetAsync(
            GatewayKeys.Routes(user.Id),
            $"{user.DeviceId}",
            new Route(id, Cluster.NewId(), TimeProvider.System.GetUtcNow().AddMinutes(1)).ToString());
        await using var witness = await RealtimeClient.ConnectAsync(cluster.Gateway1, user.OnAnotherDevice());

        using var response = await cluster.SendAsync(user.OnAnotherDevice(), conversation, "x");

        Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(witness, 1)); // The fan-out is done.
        Assert.False(await database.KeyExistsAsync(GatewayKeys.Stream(id)));
    }

    [Fact]
    public async Task Stopped_gateway_leaves_no_keys_behind()
    {
        var gateway = cluster.Start("gateway");
        var id = gateway.Services.GetRequiredService<GatewayIdentity>().Id;
        await using var connection = await valkey.ConnectAsync();
        Assert.True(await connection.GetDatabase().KeyExistsAsync(GatewayKeys.Alive(id)));
        Assert.NotNull(gateway.Services.GetRequiredService<IGatewayInbox>());

        await gateway.DisposeAsync();

        Assert.False(await connection.GetDatabase().KeyExistsAsync(GatewayKeys.Alive(id)));
    }
}
