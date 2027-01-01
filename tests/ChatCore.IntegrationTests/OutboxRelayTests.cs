using System.Net;
using ChatCore.Platform.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0302: from the transaction to the stream (ADR-0014), including CE-01.</summary>
[Collection(OutboxLoad.Name)]
public sealed class OutboxRelayTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private const string RelayConnections = """
        pg_locks WHERE locktype = 'advisory' AND granted
                   AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
        """;

    private readonly ValkeyServer _valkey = new();

    public ValueTask InitializeAsync() => _valkey.InitializeAsync();

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    [Fact]
    public async Task Sent_message_becomes_one_CloudEvent_for_every_consumer()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search", "push"]);
        var alice = User.Create();
        var conversation = await system.System.CreateConversationAsync(alice.Id);
        var clientMsgId = Cluster.NewId();

        using var first = await system.System.SendAsync(alice, conversation, "hello", clientMsgId);
        using var duplicate = await system.System.SendAsync(alice, conversation, "hello", clientMsgId);

        Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
        var id = Assert.Single(await system.OutboxIdsAsync()); // The rolled-back duplicate wrote no event.
        await system.ConsumedByAsync("search", [id]);
        await system.ConsumedByAsync("push", [id]);
        var received = system.Recorder.Handled.First().Event;
        Assert.Equal("1.0", received.SpecVersion);
        Assert.Equal("/chat-core/messaging", received.Source);
        Assert.Equal(EventSystem.MessageCreated, received.Type);
        Assert.Equal(conversation, received.Subject);
        Assert.Equal("https://schemas.chat-core.local/events.schema.json#/$defs/MessageCreatedV1", received.DataSchema);
        Assert.Equal(Cluster.WorkspaceId, received.WorkspaceId);
        Assert.NotNull(received.TraceParent);
        Assert.Equal(conversation, received.Data.GetProperty("conversation_id").GetGuid());
        Assert.Equal(1, received.Data.GetProperty("seq").GetInt64());
        Assert.Equal("hello", received.Data.GetProperty("fallback").GetString());
    }

    [Fact]
    public async Task Killing_the_relay_midway_loses_no_event()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        system.StartWorker(["search"]);
        const int Interruptions = 8;
        const int MaxRounds = 40;
        const int MaxDelay = 40; // ms
        const int MaxEvents = 3_200;
        const string Unpublished = "platform.outbox_events WHERE published_at IS NULL";
        const string Unprocessed = """
            platform.outbox_events o WHERE NOT EXISTS (
              SELECT FROM platform.processed_events p WHERE p.consumer = 'search' AND p.event_id = o.id)
            """;
        var (rounds, interrupted, delay, events, inserted) = (0, 0, MaxDelay, 200, 0);

        // CE-01: cut the connection that holds the lock while it is moving events, again and again. How long the relay
        // needs depends on the machine: after a cut that came too late, the next one comes earlier, and in the end finds more
        // events.
        while (interrupted < Interruptions)
        {
            Assert.True(rounds++ < MaxRounds, $"Only {interrupted} cuts in {MaxRounds} rounds hit a relay with events to move");
            await EventSystem.EventuallyAsync(
                async () => await system.CountAsync(RelayConnections) > 0, "a relay holds the lock");
            await system.InsertEventsAsync(events);
            inserted += events;
            await Task.Delay(Random.Shared.Next(delay + 1), TestContext.Current.CancellationToken);
            await system.System.ExecuteAsync($"SELECT pg_terminate_backend(pid) FROM {RelayConnections}");
            var isHit = await system.CountAsync(Unpublished) > 0;
            interrupted += isHit ? 1 : 0;
            events = isHit || delay > 0 ? events : Math.Min(events * 2, MaxEvents);
            delay = isHit ? Math.Min((delay * 2) + 1, MaxDelay) : delay / 2;
        }

        Assert.Equal(inserted, (await system.OutboxIdsAsync()).Count);
        await ArriveAsync(Unpublished, "published");
        await ArriveAsync(Unprocessed, "processed");

        async Task ArriveAsync(string missing, string what)
        {
            try
            {
                await EventSystem.EventuallyAsync(async () => await system.CountAsync(missing) == 0, what);
            }
            catch (Xunit.Sdk.TrueException)
            {
                var (unpublished, unprocessed) = (await system.CountAsync(Unpublished), await system.CountAsync(Unprocessed));
                await Task.Delay(3_000, TestContext.Current.CancellationToken);
                Assert.Fail(
                    $"Not every event was {what} in time. Not published: {unpublished}, not processed: {unprocessed} of "
                    + $"{inserted}; 3 s later: {await system.CountAsync(Unpublished)} and "
                    + $"{await system.CountAsync(Unprocessed)}. Falling numbers mean a slow machine, constant ones lost events.");
            }
        }
    }

    [Fact]
    public async Task Second_worker_takes_over_when_the_first_stops()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var first = system.StartWorker(["search"]);
        await system.InsertEventsAsync(1);
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        system.StartWorker(["search"]);

        await first.DisposeAsync();
        await system.InsertEventsAsync(10);

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
    }

    [Fact]
    public async Task Event_waits_in_the_outbox_while_Valkey_is_away_and_is_published_afterwards()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        await _valkey.KillAsync();
        await system.InsertEventsAsync(5);
        await Task.Delay(1_000, TestContext.Current.CancellationToken);
        Assert.Equal(5, await system.CountAsync("platform.outbox_events WHERE published_at IS NULL"));

        await _valkey.StartAgainAsync();

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
    }

    [Fact]
    public async Task Relay_lets_go_of_the_lock_after_an_error_and_reports_the_backlog()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var worker = system.StartWorker([]);
        // Something to replay (ADR-0027), which fails as well and must not come before the measurement.
        await system.InsertEventsAsync(1);
        await EventSystem.EventuallyAsync(
            async () => await system.CountAsync("platform.outbox_events WHERE published_at IS NOT NULL") == 1,
            "the relay holds the lock and has published");
        using var metrics = new GaugeReader(worker, "chat_outbox_unpublished", "chat_outbox_oldest_age_seconds");
        await _valkey.KillAsync();
        await system.InsertEventsAsync(7);

        // Between two attempts nobody holds the lock, so another worker could take over.
        await EventSystem.EventuallyAsync(
            async () => await system.CountAsync(RelayConnections) == 0, "the lock is free after an error", seconds: 5);
        // The alert OutboxBacklog depends on these while Valkey is away (QS-018).
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(metrics.Read("chat_outbox_unpublished") == 7
                && metrics.Read("chat_outbox_oldest_age_seconds") > 0),
            "the backlog is visible");
    }

    [Fact]
    public async Task Events_are_published_without_waiting_for_the_poll_interval()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        var alice = User.Create();
        var conversation = await system.System.CreateConversationAsync(alice.Id);
        (await system.System.SendAsync(alice, conversation, "warm-up")).Dispose();
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());

        for (var message = 0; message < 40; message++)
        {
            (await system.System.SendAsync(alice, conversation, "x")).Dispose();
            await Task.Delay(Random.Shared.Next(60), TestContext.Current.CancellationToken);
        }

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        var slowest = await PostgreSqlFixture.QueryAsync<double>(
            system.System.AdminConnectionString,
            "SELECT max(extract(epoch FROM published_at - occurred_at))::float8 FROM platform.outbox_events WHERE occurred_at > (SELECT min(occurred_at) FROM platform.outbox_events)",
            TestContext.Current.CancellationToken);
        Assert.InRange(slowest, 0, 0.8); // The poll interval is 1 s.
    }

    [Fact]
    public async Task Without_a_replica_the_relay_confirms_the_local_fsync_and_never_calls_WAIT()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        await system.InsertEventsAsync(10);
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());

        Assert.True(await CallsAsync("waitaof") > 0);
        Assert.Equal(0, await CallsAsync("wait"));
    }

    [Fact]
    public async Task With_a_replica_configured_an_event_counts_as_published_only_after_WAIT_confirms_it()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        // Configured, but there is none: nothing may be marked as published.
        system.StartWorker([], ("Outbox:Replicas", "1"), ("Outbox:ConfirmTimeoutMilliseconds", "100"));
        await system.InsertEventsAsync(1);

        await EventSystem.EventuallyAsync(async () => await CallsAsync("wait") > 0, "WAIT was called");

        Assert.Equal(1, await system.CountAsync("platform.outbox_events WHERE published_at IS NULL"));
        Assert.Equal(0, await CallsAsync("waitaof"));
    }

    [Fact]
    public async Task Without_an_append_only_file_nothing_is_marked_as_published()
    {
        await using var memoryOnly = new ValkeyServer(appendOnly: false);
        await memoryOnly.InitializeAsync();
        await using var system = await EventSystem.StartAsync(postgreSql, memoryOnly);
        system.StartWorker([]);
        await system.InsertEventsAsync(1);

        await using var connection = await memoryOnly.ConnectAsync();
        await EventSystem.EventuallyAsync(
            async () => await connection.GetDatabase().StreamLengthAsync(EventSystem.Stream) > 0, "the relay tried");

        Assert.Equal(1, await system.CountAsync("platform.outbox_events WHERE published_at IS NULL"));
    }

    [Fact]
    public async Task Replay_publishes_only_the_events_of_the_time_range_again()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var worker = system.StartWorker(["search"]);
        await system.InsertEventsAsync(3);
        var ids = await system.OutboxIdsAsync();
        await system.ConsumedByAsync("search", ids);
        await EventSystem.EventuallyAsync(
            async () => await system.CountAsync("platform.outbox_events WHERE published_at IS NULL") == 0, "all are published");
        await system.System.ExecuteAsync(
            $"UPDATE platform.outbox_events SET published_at = now() - interval '1 hour' WHERE id = '{ids[0]}'");
        var replay = worker.Services.GetRequiredService<OutboxReplay>();
        var now = TimeProvider.System.GetUtcNow();

        var count = await replay.RunAsync(now.AddMinutes(-5), now.AddMinutes(5), TestContext.Current.CancellationToken);

        Assert.Equal(2, count);
        await using var connection = await _valkey.ConnectAsync();
        await EventSystem.EventuallyAsync(
            async () => await connection.GetDatabase().StreamLengthAsync(EventSystem.Stream) == 5, "two events came again");
        await EventSystem.EventuallyAsync(
            async () => (await connection.GetDatabase().StreamGroupInfoAsync(EventSystem.Stream))
                .Single(group => group.Name == "search") is { Lag: 0, PendingMessageCount: 0 },
            "the consumer has seen them");
        // Idempotent by event ID: seen twice, handled once.
        Assert.All(ids, id => Assert.Equal(1, system.Recorder.Count("search", id)));
    }

    private async Task<long> CallsAsync(string command)
    {
        await using var connection = await _valkey.ConnectAsync();
        var statistics = await connection.GetServers().Single().InfoRawAsync("commandstats");
        var line = statistics?.Split('\n').FirstOrDefault(
            line => line.StartsWith($"cmdstat_{command}:", StringComparison.Ordinal));
        return line is null
            ? 0
            : long.Parse(line.Split("calls=")[1].Split(',')[0], System.Globalization.CultureInfo.InvariantCulture);
    }
}
