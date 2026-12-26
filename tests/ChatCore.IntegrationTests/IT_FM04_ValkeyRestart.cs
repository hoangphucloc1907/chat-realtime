using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>
/// STORY-0401, FM-04: Valkey restarts while messages are being sent. Every entry of the stream of a gateway reaches the
/// client, once, and the client learns that it has to look for what could not be written meanwhile.
/// </summary>
public sealed class IT_FM04_ValkeyRestart(PostgreSqlFixture postgreSql)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restart_while_messages_are_sent_loses_no_stream_entry(bool isKilled)
    {
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = new TestSystem(postgreSql, valkey);
        await system.InitializeAsync();
        var sender = User.Create();
        var receivers = new[] { User.Create(), User.Create() };
        var conversation = await system.CreateConversationAsync(sender.Id, receivers[0].Id, receivers[1].Id);
        RoleHost[] gateways = [system.Gateway1, system.Gateway2];
        await using var one = await RealtimeClient.ConnectAsync(gateways[0], receivers[0]);
        await using var two = await RealtimeClient.ConnectAsync(gateways[1], receivers[1]);
        Received[] received = [new(one), new(two)];
        using var load = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sending = Enumerable.Range(0, 4).Select(_ => SendUntilStoppedAsync()).ToArray();

        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        await (isKilled ? valkey.KillAsync() : valkey.StopAsync());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await valkey.StartAgainAsync();
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(received.All(client => client.Resyncs > 0)), "both clients were told to sync");
        // The api finds Valkey again a moment later than the gateway; from then on everything arrives. More than the 50
        // entries asked for below, because a killed server can lose those from before.
        var before = received.Select(client => client.Seqs.Count).ToArray();
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(received.Zip(before).All(pair => pair.First.Seqs.Count > pair.Second + 60)),
            "messages arrive again");
        await load.CancelAsync();
        await Task.WhenAll(sending);

        await using var admin = await valkey.ConnectAsync();
        for (var index = 0; index < gateways.Length; index++)
        {
            var id = gateways[index].Services.GetRequiredService<GatewayIdentity>().Id;
            var written = (await admin.GetDatabase().StreamRangeAsync(GatewayKeys.Stream(id)))
                .Select(entry => SeqOf(JsonDocument.Parse(entry[GatewayKeys.PayloadField].ToString()).RootElement))
                .ToArray();
            Assert.True(written.Length > 50, $"Only {written.Length} entries, so the test proves little");
            var client = received[index];
            await EventSystem.EventuallyAsync(
                () => Task.FromResult(!written.Except(client.Seqs).Any()), "every entry has arrived");
            Assert.Equal(client.Seqs.Count, client.Seqs.Distinct().Count()); // Once.
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Gateway {index + 1}: {written.Length} entries, {client.Seqs.Count} received, {await system.LastSeqAsync(conversation)} stored, {client.Resyncs} resync_required");
        }

        async Task SendUntilStoppedAsync()
        {
            while (!load.IsCancellationRequested)
            {
                using var response = await system.SendAsync(sender, conversation, "load");
                Assert.Equal(HttpStatusCode.Created, response.StatusCode); // NFR-015: Valkey is not needed to send.
            }
        }
    }

    [Fact]
    public async Task After_resync_required_the_next_message_arrives_although_Valkey_has_lost_the_routes()
    {
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = new TestSystem(postgreSql, valkey);
        await system.InitializeAsync();
        var (sender, receiver) = (User.Create(), User.Create());
        var conversation = await system.CreateConversationAsync(sender.Id, receiver.Id);
        await using var client = await RealtimeClient.ConnectAsync(system.Gateway1, receiver);

        await valkey.KillAsync();
        await valkey.StartEmptyAsync();
        Assert.Equal("resync_required", (await client.ReceiveAsync()).GetProperty("type").GetString());
        var api = system.Api.Services.GetRequiredService<IConnectionMultiplexer>();
        await EventSystem.EventuallyAsync(() => Task.FromResult(api.IsConnected), "the api has found Valkey again");

        // The client sends no ping, which would restore its route.
        using var response = await system.SendAsync(sender, conversation, "right after the sync");

        Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(client, 1));
    }

    private static long SeqOf(JsonElement frame) =>
        frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64();

    /// <summary>Everything one client gets, read all the time.</summary>
    private sealed class Received
    {
        private int _resyncs;

        public Received(RealtimeClient client) => _ = ReadAsync(client);

        public ConcurrentQueue<long> Seqs { get; } = new();

        public int Resyncs => _resyncs;

        private async Task ReadAsync(RealtimeClient client)
        {
            while (await client.TryReceiveAsync() is { } frame)
            {
                if (frame.GetProperty("type").GetString() == "resync_required")
                {
                    Assert.Equal("broker_reconnected", frame.GetProperty("data").GetProperty("reason").GetString());
                    Interlocked.Increment(ref _resyncs);
                }
                else
                {
                    Seqs.Enqueue(SeqOf(frame));
                }
            }
        }
    }
}
