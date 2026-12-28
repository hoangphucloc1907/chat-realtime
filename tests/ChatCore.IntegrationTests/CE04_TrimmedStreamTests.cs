using System.Runtime.CompilerServices;
using System.Text.Json;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>
/// CE-04, ADR-0005 §4: a gateway that was away so long that its stream was cut tells its clients to sync, and closes the
/// connections whose session has ended meanwhile.
/// </summary>
public sealed class CE04_TrimmedStreamTests(Cluster cluster, ValkeyFixture valkey) : IClassFixture<Cluster>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // Nothing was ever read before the pause.
    public async Task Gateway_whose_stream_was_cut_tells_its_clients_to_sync(bool hasReadBefore)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        var pause = new Pause();
        if (!hasReadBefore)
        {
            pause.Begin();
        }

        await using var gateway = StartPausable(pause);
        await using var ofBob = await RealtimeClient.ConnectAsync(gateway, bob);
        if (hasReadBefore)
        {
            (await cluster.SendAsync(alice, conversation, "read")).Dispose();
            Assert.Equal([1], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(ofBob, 1));
            pause.Begin();
        }

        var database = (await Admin()).GetDatabase();
        var stream = GatewayKeys.Stream(gateway.Services.GetRequiredService<GatewayIdentity>().Id);
        var first = hasReadBefore ? 2 : 1;
        for (var number = 0; number < 20; number++)
        {
            (await cluster.SendAsync(alice, conversation, $"{number}")).Dispose();
        }

        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync(stream) >= 20, "the api has written everything");
        await database.StreamTrimAsync(stream, 3);
        await Task.Delay(1_200, TestContext.Current.CancellationToken);
        pause.End();

        // The notice comes after the gateway has checked its sessions, so perhaps after the messages that are left.
        long last = first + 19;
        var seqs = new List<long>();
        var resyncs = new List<JsonElement>();
        while (resyncs.Count == 0 || !seqs.Contains(last))
        {
            var frame = await ofBob.ReceiveAsync();
            if (frame.GetProperty("type").GetString() == "resync_required")
            {
                resyncs.Add(frame.GetProperty("data"));
            }
            else
            {
                seqs.Add(frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64());
            }
        }

        var resync = Assert.Single(resyncs);
        Assert.Equal("stream_trimmed", resync.GetProperty("reason").GetString());
        Assert.Equal("all", resync.GetProperty("scope").GetString());
        // What is left still arrives, once and in order. Before it may be what the gateway had read when the pause began.
        Assert.Equal([last - 2, last - 1, last], seqs.TakeLast(3));
        Assert.Equal(seqs.Distinct().Order(), seqs);
        Assert.True(seqs.Count < 20, "Nothing was cut, so the test proves nothing");
        Assert.Empty(await ofBob.DrainAsync());
        // Afterwards everything goes on without another one.
        (await cluster.SendAsync(alice, conversation, "next")).Dispose();
        Assert.Equal([first + 20], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(ofBob, 1));
    }

    [Fact]
    public async Task Pause_without_a_cut_needs_no_sync()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        var pause = new Pause();
        await using var gateway = StartPausable(pause);
        await using var ofBob = await RealtimeClient.ConnectAsync(gateway, bob);
        pause.Begin();
        for (var number = 1; number <= 150; number++) // More than one read gets at once.
        {
            (await cluster.SendAsync(alice, conversation, $"{number}")).Dispose();
        }

        await Task.Delay(1_200, TestContext.Current.CancellationToken);
        pause.End();

        Assert.Equal(
            Enumerable.Range(1, 150).Select(seq => (long)seq),
            await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(ofBob, 150));
        Assert.Empty(await ofBob.DrainAsync());
    }

    [Fact]
    public async Task Session_that_ended_in_the_part_that_was_cut_loses_its_connection()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        var pause = new Pause();
        await using var gateway = StartPausable(pause);
        await using var ofBob = await RealtimeClient.ConnectAsync(gateway, bob);
        (await cluster.SendAsync(alice, conversation, "read")).Dispose();
        await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(ofBob, 1);
        pause.Begin();
        var database = (await Admin()).GetDatabase();
        var id = gateway.Services.GetRequiredService<GatewayIdentity>().Id;
        var session = await SessionOfAsync(database, id);
        // What the worker does when a session ends (F16); its entry for the gateway is the one that is cut.
        await database.StringSetAsync($"auth:revoked:{session}", "1", TimeSpan.FromMinutes(1));
        (await cluster.SendAsync(alice, conversation, "cut")).Dispose();
        (await cluster.SendAsync(alice, conversation, "stays")).Dispose();
        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync(GatewayKeys.Stream(id)) >= 3, "everything was written");
        await database.StreamTrimAsync(GatewayKeys.Stream(id), 1);
        await Task.Delay(1_200, TestContext.Current.CancellationToken);
        pause.End();

        Assert.Equal(4003, await ofBob.WaitForCloseAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Stream_of_a_gateway_that_dies_without_a_word_disappears_and_nobody_brings_it_back()
    {
        // ADR-0005 §8. As left behind by a process that was killed: nobody withdraws, and nobody extends the expiry.
        var database = (await Admin()).GetDatabase();
        var gateway = cluster.Start("gateway");
        var id = gateway.Services.GetRequiredService<GatewayIdentity>().Id;
        var stream = GatewayKeys.Stream(id);
        var before = (await database.KeyTimeToLiveAsync(stream))!.Value;
        Assert.InRange(before, TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(10));
        await using var client = await RealtimeClient.ConnectAsync(gateway, User.Create());

        // Writing does not extend it.
        await database.ExecuteAsync("XADD", stream, "NOMKSTREAM", "MAXLEN", "~", 100_000, "*", "control", "x");
        Assert.True((await database.KeyTimeToLiveAsync(stream))!.Value <= TimeSpan.FromMinutes(10));

        await gateway.DisposeAsync();
        await database.ExecuteAsync("XADD", stream, "NOMKSTREAM", "MAXLEN", "~", 100_000, "*", "control", "x");
        Assert.False(await database.KeyExistsAsync(stream));
    }

    private Task<ConnectionMultiplexer> Admin() => valkey.ConnectAsync();

    private static async Task<Guid> SessionOfAsync(IDatabase database, Guid gateway)
    {
        await foreach (var key in database.Multiplexer.GetServers().Single().KeysAsync(pattern: "rt:session:*"))
        {
            if (await database.SetContainsAsync(key, $"{gateway}"))
            {
                return Guid.Parse($"{key}"["rt:session:".Length..]);
            }
        }

        throw new InvalidOperationException("The gateway has no session");
    }

    private RoleHost StartPausable(Pause pause) => cluster.Start("gateway", services =>
    {
        var original = services.Single(service => service.ServiceType == typeof(IGatewayInbox));
        services.AddSingleton(original.ImplementationType!);
        services.Replace(ServiceDescriptor.Singleton<IGatewayInbox>(provider =>
            new PausableInbox((IGatewayInbox)provider.GetRequiredService(original.ImplementationType!), pause)));
    });

    /// <summary>As a process that gets no time: it takes nothing from its stream until the end of the pause.</summary>
    private sealed class Pause
    {
        private volatile bool _isPaused;

        public void Begin() => _isPaused = true;

        public void End() => _isPaused = false;

        public async Task WaitAsync(CancellationToken cancellationToken)
        {
            while (_isPaused)
            {
                await Task.Delay(20, cancellationToken);
            }
        }
    }

    private sealed class PausableInbox(IGatewayInbox original, Pause pause) : IGatewayInbox
    {
        public async IAsyncEnumerable<InboxEntry> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await pause.WaitAsync(cancellationToken);
            await foreach (var entry in original.ReadAsync(cancellationToken))
            {
                await pause.WaitAsync(cancellationToken);
                yield return entry;
            }
        }
    }
}
