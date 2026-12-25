using System.Text.Json;
using ChatCore.Platform.Events;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0314 (ADR-0027): a relay that gets the lock publishes the last 10 seconds of the outbox again.</summary>
[Collection(OutboxLoad.Name)]
public sealed class OutboxTakeoverTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private const string BrokenStream = "events:broken";
    private const string RelayConnections = """
        pg_locks WHERE locktype = 'advisory' AND granted
                   AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
        """;

    private const string Unpublished = "platform.outbox_events WHERE published_at IS NULL";
    private readonly ValkeyServer _valkey = new();

    public ValueTask InitializeAsync() => _valkey.InitializeAsync();

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    [Fact]
    public async Task Interval_is_the_ten_seconds_before_the_last_publication_however_long_ago_that_was()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        // Seconds before the last publication, which was three hours ago. The order of the IDs is another one.
        var before = await InsertPublishedAsync(system, [10, 3600, 0, 10.001, 9.999]);
        await system.InsertEventsAsync(2);
        var added = (await system.OutboxIdsAsync()).Except(before).ToArray();
        var times = await PublishedAtAsync(system);

        system.StartWorker([]);

        await EventSystem.EventuallyAsync(async () => await system.CountAsync(Unpublished) == 0, "all are published");
        // The old ones first, then what is new, and each once.
        Assert.Equal([before[0], before[2], before[4], .. added], await PublishedIdsAsync(_valkey));
        var after = await PublishedAtAsync(system);
        Assert.Equal(times[before[1]], after[before[1]]);
        Assert.Equal(times[before[3]], after[before[3]]);
        Assert.All([before[0], before[2], before[4]], id => Assert.True(after[id] > times[id]!.Value.AddHours(1)));
    }

    [Fact]
    public async Task Events_that_the_host_lost_after_they_were_marked_arrive_after_the_next_start()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var first = system.StartWorker([]);
        await system.InsertEventsAsync(5);
        await EventSystem.EventuallyAsync(async () => await system.CountAsync(Unpublished) == 0, "all are published");
        await first.DisposeAsync();
        await using (var connection = await _valkey.ConnectAsync())
        {
            // What a crash of the host does to the part of the append-only file that is not on disk yet.
            Assert.True(await connection.GetDatabase().KeyDeleteAsync(EventSystem.Stream));
        }

        system.StartWorker(["search"]);

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
    }

    [Fact]
    public async Task Repeated_failures_change_nothing_and_do_not_reach_further_back()
    {
        // Without an append-only file WAITAOF refuses every confirmation, but the events are on the stream.
        await using var unsafeValkey = new ValkeyServer(appendOnly: false);
        await unsafeValkey.InitializeAsync();
        await using var system = await EventSystem.StartAsync(postgreSql, unsafeValkey);
        // If one round moved the interval by up to 10 s, the next ones would find the older events.
        var ids = await InsertPublishedAsync(system, [0, 5, 9, 12, 18, 25, 40]);
        await system.InsertEventsAsync(1);
        var times = await PublishedAtAsync(system);

        system.StartWorker([]);

        await EventSystem.EventuallyAsync(
            async () => (await PublishedIdsAsync(unsafeValkey)).Count >= 4 * 3, "four rounds have failed");
        Assert.Equal(ids[..3].Order(), (await PublishedIdsAsync(unsafeValkey)).Distinct().Order());
        Assert.Equal(times, await PublishedAtAsync(system));

        await using var connection = await unsafeValkey.ConnectAsync();
        await connection.GetServers().Single().ConfigSetAsync("appendonly", "yes");

        await EventSystem.EventuallyAsync(async () => await system.CountAsync(Unpublished) == 0, "all are published");
        var after = await PublishedAtAsync(system);
        Assert.All(ids[..3], id => Assert.True(after[id] > times[id]));
        Assert.All(ids[3..], id => Assert.Equal(times[id], after[id]));
        Assert.DoesNotContain(await PublishedIdsAsync(unsafeValkey), ids[3..].Contains);
    }

    [Fact]
    public async Task Nothing_is_marked_while_a_part_of_a_long_interval_is_missing()
    {
        // More than two batches. If the first one were marked alone, the last publication would be now, and the rest
        // would lie outside of the interval of the next attempt: lost.
        const int Count = 1_200;
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var ids = await InsertPublishedAsync(system, [.. Enumerable.Range(0, Count).Select(index => index % 10.0)]);
        await system.System.ExecuteAsync(
            $"UPDATE platform.outbox_events SET stream = '{BrokenStream}' WHERE id = '{ids[^1]}'");
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await database.StringSetAsync(BrokenStream, "XADD fails on this type");
        var times = await PublishedAtAsync(system);

        system.StartWorker([]);

        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync(EventSystem.Stream) >= 2 * (Count - 1), "two rounds have failed");
        Assert.Equal(times, await PublishedAtAsync(system));

        await database.KeyDeleteAsync(BrokenStream);

        await EventSystem.EventuallyAsync(
            async () => await system.CountAsync(
                "platform.outbox_events WHERE published_at < now() - interval '1 hour'") == 0,
            "the whole interval is marked");
        Assert.Equal(1, await database.StreamLengthAsync(BrokenStream));
    }

    [Fact]
    public async Task Replays_become_rare_while_something_new_cannot_be_published()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await InsertPublishedAsync(system, [0, 1, 2]);
        await system.InsertEventsAsync(1);
        await system.System.ExecuteAsync(
            $"UPDATE platform.outbox_events SET stream = '{BrokenStream}' WHERE published_at IS NULL");
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await database.StringSetAsync(BrokenStream, "XADD fails on this type");

        system.StartWorker([]);
        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync(EventSystem.Stream) >= 3, "the first round has failed");
        await Task.Delay(6_000, TestContext.Current.CancellationToken);

        // Rounds after 0, 1, 3 and 7 seconds. One per second would fill the memory of Valkey with copies.
        Assert.InRange(await database.StreamLengthAsync(EventSystem.Stream), 2 * 3, 4 * 3);
    }

    [Fact]
    public async Task Waiting_worker_replays_only_when_it_takes_over()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var first = system.StartWorker(["search"]);
        await system.InsertEventsAsync(3);
        await EventSystem.EventuallyAsync(async () => await system.CountAsync(Unpublished) == 0, "all are published");
        var ids = await system.OutboxIdsAsync();
        system.StartWorker(["search"]);
        await Task.Delay(3_000, TestContext.Current.CancellationToken); // It asks for the lock every 2 s.
        Assert.Equal(ids, await PublishedIdsAsync(_valkey));

        await first.DisposeAsync();
        await EventSystem.EventuallyAsync(
            async () => (await PublishedIdsAsync(_valkey)).Count >= 6, "the second worker has taken over");
        await system.InsertEventsAsync(1);
        await EventSystem.EventuallyAsync(async () => await system.CountAsync(Unpublished) == 0, "the new one is published");

        var all = await system.OutboxIdsAsync();
        Assert.Equal([.. ids, .. ids, all[^1]], await PublishedIdsAsync(_valkey));
        await system.ConsumedByAsync("search", all);
        // The first worker had handled them, so the copies are skipped.
        Assert.All(all, id => Assert.Equal(1, system.Recorder.Count("search", id)));
    }

    [Fact]
    public async Task Relay_that_loses_the_lock_while_it_publishes_can_mark_nothing_afterwards()
    {
        using var gate = new Gate();
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.System.Start("worker", services => HoldAfterPublishing(services, gate));
        await system.InsertEventsAsync(3);
        var ids = await system.OutboxIdsAsync();
        Assert.True(await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        // The events are on the stream, but not marked, when the first relay loses its connection and with it the lock.
        await system.System.ExecuteAsync($"SELECT pg_terminate_backend(pid) FROM {RelayConnections}");
        system.StartWorker([]);
        await EventSystem.EventuallyAsync(
            async () => await system.CountAsync(Unpublished) == 0, "the second worker has published them");
        var times = await PublishedAtAsync(system);
        Assert.Equal([.. ids, .. ids], await PublishedIdsAsync(_valkey));

        gate.Open();
        // Long enough for its next attempts: the lock is taken, so it neither marks nor replays anything.
        await Task.Delay(3_000, TestContext.Current.CancellationToken);

        Assert.Equal(times, await PublishedAtAsync(system));
        Assert.Equal(6, (await PublishedIdsAsync(_valkey)).Count);
        Assert.Equal(1, await system.CountAsync(RelayConnections));
    }

    [Fact]
    public async Task Handing_over_again_and_again_under_load_loses_no_event_and_repeats_only_recent_ones()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        var old = await InsertPublishedAsync(system, [0, 11, 15, 21, 60]);
        system.StartWorker([]);
        system.StartWorker([]);
        for (var round = 0; round < 6; round++)
        {
            await EventSystem.EventuallyAsync(
                async () => await system.CountAsync(RelayConnections) > 0, "a relay holds the lock");
            await system.InsertEventsAsync(700);
            await Task.Delay(Random.Shared.Next(60), TestContext.Current.CancellationToken);
            await system.System.ExecuteAsync($"SELECT pg_terminate_backend(pid) FROM {RelayConnections}");
        }

        await EventSystem.EventuallyAsync(async () => await system.CountAsync(Unpublished) == 0, "all are published");
        var published = (await PublishedIdsAsync(_valkey)).ToHashSet();
        Assert.Subset(published, (await system.OutboxIdsAsync()).Except(old[1..]).ToHashSet());
        Assert.DoesNotContain(published, old[1..].Contains);
    }

    /// <summary>Events that were published three hours ago, and the given number of seconds before that.</summary>
    private static async Task<Guid[]> InsertPublishedAsync(EventSystem system, double[] secondsBefore)
    {
        var ids = secondsBefore.Select(_ => Cluster.NewId()).Order().ToArray();
        await using var connection = new NpgsqlConnection(system.System.AdminConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            $$"""
            INSERT INTO platform.outbox_events
              (id, aggregate_type, aggregate_id, type, stream, payload, occurred_at, published_at)
            SELECT id, 'conversation', gen_random_uuid(), '{{EventSystem.MessageCreated}}', '{{EventSystem.Stream}}',
                   '{"n": 1}', now() - interval '4 hours', now() - interval '3 hours' - seconds * interval '1 second'
              FROM unnest(@ids, @seconds) AS event (id, seconds)
            """,
            connection);
        command.Parameters.AddWithValue("ids", ids);
        command.Parameters.AddWithValue("seconds", secondsBefore);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return ids;
    }

    private static async Task<SortedDictionary<Guid, DateTime?>> PublishedAtAsync(EventSystem system)
    {
        await using var connection = new NpgsqlConnection(system.System.AdminConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT id, published_at FROM platform.outbox_events", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var times = new SortedDictionary<Guid, DateTime?>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            times[reader.GetGuid(0)] = await reader.IsDBNullAsync(1, TestContext.Current.CancellationToken)
                ? null
                : reader.GetDateTime(1);
        }

        return times;
    }

    /// <summary>The events of the stream in the order in which they were added, copies included.</summary>
    private static async Task<IReadOnlyList<Guid>> PublishedIdsAsync(ValkeyServer valkey)
    {
        await using var connection = await valkey.ConnectAsync();
        var entries = await connection.GetDatabase().StreamRangeAsync(EventSystem.Stream);
        return [.. entries.Select(entry =>
        {
            using var body = JsonDocument.Parse(entry[ValkeyEventBus.Field].ToString());
            return body.RootElement.GetProperty("id").GetGuid();
        })];
    }

    private static void HoldAfterPublishing(IServiceCollection services, Gate gate)
    {
        var original = services.Single(service => service.ServiceType == typeof(IEventBus));
        services.Remove(original);
        services.AddSingleton<IEventBus>(provider => new HeldEventBus(
            (IEventBus)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!), gate));
    }

    /// <summary>Stops a relay between the confirmation of its first batch and the update in the outbox.</summary>
    private sealed class Gate : IDisposable
    {
        private readonly SemaphoreSlim _open = new(0);

        public SemaphoreSlim Reached { get; } = new(0);

        public void Open() => _open.Release();

        public async Task PassAsync(CancellationToken cancellationToken)
        {
            Reached.Release();
            await _open.WaitAsync(cancellationToken);
            _open.Release(); // Stays open.
        }

        public void Dispose()
        {
            _open.Dispose();
            Reached.Dispose();
        }
    }

    private sealed class HeldEventBus(IEventBus bus, Gate gate) : IEventBus
    {
        public async Task PublishAsync(IReadOnlyList<SerializedEvent> events, CancellationToken cancellationToken)
        {
            await bus.PublishAsync(events, cancellationToken);
            await gate.PassAsync(cancellationToken);
        }
    }
}

/// <summary>
/// The classes that move thousands of events run one after the other: side by side they slow each other down so much
/// that their time limits say nothing about the relay any more.
/// </summary>
internal static class OutboxLoad
{
    public const string Name = "Outbox load";
}
