using System.Diagnostics;
using System.Net.WebSockets;

namespace ChatCore.IntegrationTests;

/// <summary>The part of chatcore.v1 the walking skeleton needs (realtime-protocol §2, §5, §12, §13).</summary>
public sealed class GatewayProtocolTests(Cluster cluster) : IClassFixture<Cluster>
{
    private static readonly string[] _unknownCapabilities = ["future.v9"];

    [Fact]
    public async Task Hello_is_answered_with_the_limits_and_the_data_epoch()
    {
        var user = User.Create();
        await using var client = await RealtimeClient.OpenAsync(cluster.Gateway1, user.Token);
        await client.SendAsync(
            "hello", new { client = new { name = "test", version = "1" }, capabilities = _unknownCapabilities });

        var data = (await client.ReceiveAsync()).GetProperty("data");

        Assert.Equal(1, data.GetProperty("data_epoch").GetInt32());
        Assert.Equal(25_000, data.GetProperty("heartbeat_interval_ms").GetInt32());
        Assert.Equal(60_000, data.GetProperty("idle_timeout_ms").GetInt32());
        Assert.Equal(4_096, data.GetProperty("max_client_frame_bytes").GetInt32());
        Assert.Empty(data.GetProperty("capabilities").EnumerateArray());
        Assert.NotEqual(Guid.Empty, data.GetProperty("connection_id").GetGuid());
        Assert.NotEqual(Guid.Empty, data.GetProperty("session_id").GetGuid());
    }

    [Fact]
    public async Task Ping_is_answered_with_a_pong_that_refers_to_it()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());

        Assert.Empty(await client.DrainAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("dev.not-a-uuid.not-a-uuid")]
    public async Task Invalid_ticket_closes_with_4001(string ticket)
    {
        await using var client = await RealtimeClient.OpenAsync(cluster.Gateway1, ticket);

        Assert.Equal(4001, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Frame_before_hello_gets_the_error_hello_required()
    {
        await using var client = await RealtimeClient.OpenAsync(cluster.Gateway1, User.Create().Token);
        var ping = await client.SendAsync("ping", new { });

        var frame = await client.ReceiveAsync();

        Assert.Equal("error", frame.GetProperty("type").GetString());
        Assert.Equal("hello_required", frame.GetProperty("data").GetProperty("code").GetString());
        Assert.Equal(ping, frame.GetProperty("ref").GetGuid());
    }

    [Fact]
    public async Task Missing_hello_closes_with_4400()
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:HelloTimeoutSeconds", "1"));
        await using var client = await RealtimeClient.OpenAsync(gateway, User.Create().Token);

        Assert.Equal(4400, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task TH14_frames_before_hello_do_not_extend_the_time_for_it()
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:HelloTimeoutSeconds", "1"));
        await using var client = await RealtimeClient.OpenAsync(gateway, User.Create().Token);

        var closed = client.WaitForCloseAsync(TimeSpan.FromSeconds(5));
        // Three times as long as the client has, and not for ever.
        for (var sent = 0; sent < 30 && !closed.IsCompleted; sent++)
        {
            try
            {
                await client.SendAsync("ping", new { });
            }
            catch (WebSocketException)
            {
                break; // Closed between the check and the frame.
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        Assert.Equal(4400, await closed);
    }

    [Fact]
    public async Task Silent_client_is_closed_with_1001()
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:IdleTimeoutSeconds", "1"));
        await using var client = await RealtimeClient.ConnectAsync(gateway, User.Create());

        Assert.Equal(1001, await client.WaitForCloseAsync());
    }

    [Theory]
    [InlineData("{", 4400)]
    [InlineData("[]", 4400)]
    [InlineData("large", 1009)]
    public async Task Broken_frame_closes_the_connection(string frame, int code)
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());

        await client.SendTextAsync(frame == "large" ? new string(' ', 5000) : frame);

        Assert.Equal(code, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Unknown_frame_type_is_ignored()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        await client.SendAsync("future.frame", new { x = 1 });

        Assert.Empty(await client.DrainAsync());
    }

    [Fact]
    public async Task Ping_of_an_old_connection_does_not_take_the_route_back_from_another_gateway()
    {
        var user = User.Create();
        var conversation = await cluster.CreateConversationAsync(user.Id);
        await using var old = await RealtimeClient.ConnectAsync(cluster.Gateway1, user);
        await using var current = await RealtimeClient.ConnectAsync(cluster.Gateway2, user);

        await old.SendAsync("ping", new { });

        Assert.Equal(4002, await old.WaitForCloseAsync());
        using var response = await cluster.SendAsync(user.OnAnotherDevice(), conversation, "x");
        Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(current, 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stopping_gateway_closes_every_connection_with_1001(bool afterHello)
    {
        var gateway = cluster.Start("gateway");
        await using var client = afterHello
            ? await RealtimeClient.ConnectAsync(gateway, User.Create())
            : await RealtimeClient.OpenAsync(gateway, User.Create().Token);
        var watch = Stopwatch.StartNew();

        var closed = client.WaitForCloseAsync();
        await gateway.DisposeAsync();

        Assert.Equal(1001, await closed);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(8));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_connection_of_a_device_receives_the_messages_and_the_old_one_does_not(bool sameGateway)
    {
        var user = User.Create();
        var conversation = await cluster.CreateConversationAsync(user.Id);
        await using var old = await RealtimeClient.ConnectAsync(cluster.Gateway1, user);
        await using var current = await RealtimeClient.ConnectAsync(
            sameGateway ? cluster.Gateway1 : cluster.Gateway2, user);
        if (sameGateway)
        {
            Assert.Equal(4002, await old.WaitForCloseAsync());
        }
        else
        {
            // Closing the old connection must not remove the route of the new one.
            await old.DisposeAsync();
        }

        using var response = await cluster.SendAsync(user.OnAnotherDevice(), conversation, "x");

        Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(current, 1));
    }
}
