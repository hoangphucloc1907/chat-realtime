using System.Diagnostics;
using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static ChatCore.IntegrationTests.Repairs;

namespace ChatCore.IntegrationTests;

/// <summary>An api that delivers and a worker, on a Valkey server of their own, because every worker reads all events.</summary>
public sealed class RepairSystem(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private readonly ValkeyServer _valkey = new();

    public TestSystem System { get; private set; } = null!;

    public ValkeyServer Valkey => _valkey;

    public async ValueTask InitializeAsync()
    {
        await _valkey.InitializeAsync();
        System = new TestSystem(postgreSql, _valkey);
        await System.InitializeAsync();
        System.Start("worker");
    }

    public async ValueTask DisposeAsync()
    {
        await System.DisposeAsync();
        await _valkey.DisposeAsync();
    }
}

/// <summary>
/// STORY-0403, ADR-0005 §6: a message that was stored but never handed to the gateways reaches the recipients all the same.
/// </summary>
public sealed class IT_FM04_FanoutRepair(RepairSystem repair) : IClassFixture<RepairSystem>
{
    /// <summary>The acceptance criterion.</summary>
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);

    private TestSystem System => repair.System;

    [Fact]
    public async Task Message_that_the_api_could_not_hand_over_arrives_within_10_seconds()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var ofAlice = await RealtimeClient.ConnectAsync(System.Gateway2, alice.OnAnotherDevice());
        await using var broken = System.StartApi(new LostFanout());
        var watch = Stopwatch.StartNew();
        var key = Cluster.NewId();

        await System.SentAsync(broken, alice, conversation, "Lost", key);

        var frame = await MessageAsync(ofBob);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(3), _limit);
        Assert.Equal(1, SeqOf(frame));
        // The same object as over REST, for each reader (SEC-021).
        Assert.Equal(await OverRestAsync(bob, conversation), Text(frame));
        var own = await MessageAsync(ofAlice);
        Assert.Equal(key, own.GetProperty("data").GetProperty("message").GetProperty("client_msg_id").GetGuid());
        Assert.True(await IsMarkedAsync(conversation, 1));
        TestContext.Current.TestOutputHelper?.WriteLine($"Repaired after {watch.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public async Task Messages_still_in_the_queue_of_an_api_that_stops_arrive()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        var stopping = System.StartApi(new HangingFanout());
        for (var number = 1; number <= 20; number++)
        {
            await System.SentAsync(stopping, alice, conversation, $"{number}");
        }

        await stopping.DisposeAsync(); // Waits 10 s for the queue, then gives up.

        Assert.Equal(Enumerable.Range(1, 20).Select(seq => (long)seq), await SeqsAsync(ofBob, 20));
    }

    [Fact]
    public async Task Message_that_was_delivered_is_not_sent_again()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);

        await System.SentAsync(System.Api, alice, conversation, "Once");

        Assert.Equal([1], await SeqsAsync(ofBob, 1));
        await Task.Delay(TimeSpan.FromSeconds(7), TestContext.Current.CancellationToken);
        Assert.Empty(await ofBob.DrainAsync());
    }

    [Fact]
    public async Task Repair_sends_the_message_as_it_is_now_and_never_what_was_recalled()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var broken = System.StartApi(new LostFanout());
        await System.SentAsync(broken, alice, conversation, "Secret");

        // As STORY-0311 will do it.
        await System.ExecuteAsync(
            $"UPDATE messaging.messages SET content = NULL, fallback = NULL, deleted_at = now(), mod_seq = 1 WHERE conversation_id = '{conversation}'");

        var frame = await MessageAsync(ofBob);
        Assert.DoesNotContain("Secret", frame.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, frame.GetProperty("data").GetProperty("message").GetProperty("mod_seq").GetInt64());
        Assert.Equal(await OverRestAsync(bob, conversation), Text(frame));
    }

    [Fact]
    public async Task Somebody_removed_before_the_repair_gets_only_what_was_sent_before_the_removal()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob, carol);
        await WaitUntilMarkedAsync(group, 1); // Or whoever connects meanwhile gets "group created" as well.
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(System.Gateway1, carol);
        await using var broken = System.StartApi(new LostFanout());
        await System.SentAsync(broken, alice, group, "Before");
        using var removed = await System.RemoveAsync(alice, group, bob.Id, broken);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await System.SentAsync(broken, alice, group, "After");

        Assert.Equal([2, 3, 4], (await SeqsAsync(ofCarol, 3)).Order());
        Assert.Equal([2, 3], (await SeqsAsync(ofBob, 2)).Order()); // The removal itself is the last one.
        Assert.All(await ofBob.DrainAsync(), frame => Assert.Equal("membership.changed", TypeOf(frame)));
    }

    [Fact]
    public async Task Membership_changed_is_repeated_as_well()
    {
        var (alice, bob, dave) = (User.Create(), User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob);
        await using var ofDave = await RealtimeClient.ConnectAsync(System.Gateway1, dave);
        await using var broken = System.StartApi(new LostFanout());

        using var added = await System.AddAsync(alice, group, [dave.Id], api: broken);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);

        var types = new[] { TypeOf(await ofDave.ReceiveAsync()), TypeOf(await ofDave.ReceiveAsync()) };
        Assert.Equal(["membership.changed", "message.new"], types.Order());
    }

    [Fact]
    public async Task Normal_delivery_at_the_moment_of_the_repair_gives_the_same_message_at_most_twice()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        for (var round = 1; round <= 3; round++)
        {
            // Around the 5 s after which the repair looks; the hook itself may take 5 s.
            await using var slow = System.StartApi(new LateFanout(TimeSpan.FromMilliseconds(4_700 + (round * 80))));
            await System.SentAsync(slow, alice, conversation, $"{round}");

            var first = await MessageAsync(ofBob);
            await Task.Delay(1_500, TestContext.Current.CancellationToken);
            var again = (await ofBob.DrainAsync()).ToList();

            Assert.Equal(round, SeqOf(first));
            Assert.InRange(again.Count, 0, 1);
            Assert.All(again, frame => Assert.Equal(Text(first), Text(frame)));
            TestContext.Current.TestOutputHelper?.WriteLine($"Round {round}: {again.Count + 1} time(s)");
        }
    }

    private async Task<bool> IsMarkedAsync(Guid conversation, long seq)
    {
        await using var admin = await repair.Valkey.ConnectAsync();
        return await admin.GetDatabase().KeyExistsAsync(GatewayKeys.FanoutDone(conversation, seq));
    }

    /// <summary>The api delivers in the background, after its answer.</summary>
    private async Task WaitUntilMarkedAsync(Guid conversation, long seq)
    {
        var watch = Stopwatch.StartNew();
        while (!await IsMarkedAsync(conversation, seq))
        {
            Assert.True(watch.Elapsed < _limit, "The message was not delivered.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private async Task<string> OverRestAsync(User reader, Guid conversation)
    {
        using var response = await System.GetAsync(reader, $"/v1/conversations/{conversation}/messages?after_seq=0");
        return (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items")[0].GetRawText();
    }
}

/// <summary>What the repair does with many messages at once, each test on servers of its own.</summary>
public sealed class IT_FM04_RepairBacklog(PostgreSqlFixture postgreSql)
{
    [Fact]
    public async Task Two_workers_repair_a_long_backlog_after_Valkey_was_away()
    {
        const int Count = 1_000;
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = new TestSystem(postgreSql, valkey);
        await system.InitializeAsync();
        var (alice, bob) = (User.Create(), User.Create());
        var conversations = new List<Guid>();
        for (var number = 0; number < 10; number++)
        {
            conversations.Add(await system.CreateConversationAsync(alice.Id, bob.Id));
        }

        await using var broken = system.StartApi(new LostFanout());
        // From the beginning: what is repaired while nobody is connected reaches nobody, and a client that comes later syncs.
        await using var ofBob = await RealtimeClient.ConnectAsync(system.Gateway1, bob);
        system.Start("worker");
        system.Start("worker");
        await Parallel.ForAsync(0, Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (number, _) =>
            await system.SentAsync(broken, alice, conversations[number % conversations.Count], $"{number}"));

        // While the workers wait for the first of them, or are at work. A killed server may also lose frames it has
        // confirmed; then the gateway tells its clients to sync (IT_FM04_ValkeyRestart).
        await valkey.StopAsync();
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        await valkey.StartAgainAsync();
        var watch = Stopwatch.StartNew();
        var seen = new Dictionary<(Guid Conversation, long Seq), int>();
        while (seen.Count < Count)
        {
            var frame = await MessageAsync(ofBob, TimeSpan.FromSeconds(30));
            var message = frame.GetProperty("data").GetProperty("message");
            var place = (message.GetProperty("conversation_id").GetGuid(), SeqOf(frame));
            seen[place] = seen.GetValueOrDefault(place) + 1;
        }

        Assert.All(conversations, id => Assert.Equal(Count / 10, seen.Keys.Count(place => place.Conversation == id)));
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{Count} messages {watch.Elapsed.TotalSeconds:F1} s after Valkey was back, {seen.Values.Sum() - Count} twice");
    }

    [Fact]
    public async Task Old_backlog_sends_only_the_newest_message_and_to_people_who_left_their_last_one()
    {
        // The marks have expired by then, so nobody knows any more what was delivered. A client that gets the newest message
        // finds everything before it by seq.
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = new TestSystem(postgreSql, valkey);
        await system.InitializeAsync();
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await system.CreateGroupAsync(alice, bob, carol);
        await using var broken = system.StartApi(new LostFanout());
        for (var seq = 2; seq <= 30; seq++)
        {
            if (seq == 12)
            {
                using var removed = await system.RemoveAsync(alice, group, bob.Id, broken);
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
                continue;
            }

            await system.SentAsync(broken, alice, group, $"{seq}");
        }

        await system.ExecuteAsync("UPDATE platform.outbox_events SET occurred_at = now() - interval '10 minutes'");
        await using var ofBob = await RealtimeClient.ConnectAsync(system.Gateway1, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(system.Gateway1, carol);

        system.Start("worker");

        Assert.Equal([30], await SeqsAsync(ofCarol, 1));
        // It may have arrived in time: the age of the message must not count as a slow delivery (SLO-03).
        await using var admin = await valkey.ConnectAsync();
        var stream = GatewayKeys.Stream(system.Gateway1.Services.GetRequiredService<GatewayIdentity>().Id);
        Assert.All(
            await admin.GetDatabase().StreamRangeAsync(stream),
            entry => Assert.Equal("", entry[GatewayKeys.ReceivedAtField]));
        Assert.Equal([12], await SeqsAsync(ofBob, 1));
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        Assert.Empty(await ofCarol.DrainAsync());
        Assert.All(await ofBob.DrainAsync(), frame => Assert.Equal("membership.changed", TypeOf(frame)));
    }
}

/// <summary>An api that loses frames, and what clients get.</summary>
internal static class Repairs
{
    public static RoleHost StartApi(this TestSystem system, IRealtimeFanout fanout) =>
        system.Start("api", services =>
        {
            if (fanout is LateFanout late)
            {
                var original = services.Single(service => service.ServiceType == typeof(IRealtimeFanout));
                services.AddSingleton(original.ImplementationType!);
                services.Replace(ServiceDescriptor.Singleton<IRealtimeFanout>(provider =>
                    late.Around((IRealtimeFanout)provider.GetRequiredService(original.ImplementationType!))));
                return;
            }

            services.Replace(ServiceDescriptor.Singleton(fanout));
        });

    public static async Task SentAsync(
        this TestSystem system, RoleHost api, User sender, Guid conversation, string text, Guid? key = null)
    {
        using var response = await system.SendContentAsync(
            sender, conversation, TestSystem.TextBody(text, key), api);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static async Task<JsonElement> MessageAsync(RealtimeClient client, TimeSpan? timeout = null)
    {
        while (true)
        {
            var frame = await client.ReceiveAsync(timeout);
            if (TypeOf(frame) == "message.new")
            {
                return frame;
            }
        }
    }

    public static async Task<List<long>> SeqsAsync(RealtimeClient client, int count)
    {
        var seqs = new List<long>();
        while (seqs.Count < count)
        {
            seqs.Add(SeqOf(await MessageAsync(client)));
        }

        return seqs;
    }

    public static string TypeOf(JsonElement frame) => frame.GetProperty("type").GetString()!;

    public static long SeqOf(JsonElement frame) =>
        frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64();

    public static string Text(JsonElement frame) => frame.GetProperty("data").GetProperty("message").GetRawText();

    /// <summary>As if the api died right after the commit.</summary>
    public sealed class LostFanout : IRealtimeFanout
    {
        public Task PublishAsync(IReadOnlyCollection<Delivery> deliveries, DateTimeOffset receivedAt, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test loses every frame");

        public Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    /// <summary>The first message never gets through, so the others stay in the queue.</summary>
    public sealed class HangingFanout : IRealtimeFanout
    {
        public Task PublishAsync(IReadOnlyCollection<Delivery> deliveries, DateTimeOffset receivedAt, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        public Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    public sealed class LateFanout(TimeSpan delay) : IRealtimeFanout
    {
        private IRealtimeFanout _original = null!;

        public LateFanout Around(IRealtimeFanout original)
        {
            _original = original;
            return this;
        }

        public async Task PublishAsync(IReadOnlyCollection<Delivery> deliveries, DateTimeOffset receivedAt, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, cancellationToken);
            await _original.PublishAsync(deliveries, receivedAt, cancellationToken);
        }

        public Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
            _original.MarkDeliveredAsync(conversationId, seq, cancellationToken);

        public Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
            _original.IsDeliveredAsync(conversationId, seq, cancellationToken);
    }
}
