using System.Diagnostics.Metrics;
using System.Text.Json;
using ChatCore.Platform.Events;
using ChatCore.Platform.Json;
using ChatCore.Platform.Outbox;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0316: workers on a stream that is older than 24 hours, and the limit of `replay-outbox` (ADR-0032).</summary>
public sealed class EventRetentionTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private readonly ValkeyServer _valkey = new();

    public ValueTask InitializeAsync() => _valkey.InitializeAsync();

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    [Fact]
    public async Task Worker_that_starts_after_three_days_reads_every_event_also_when_one_consumer_is_slow()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        var ids = await AddEventsAsync(database, 130, TimeSpan.FromDays(3)); // Almost three pages.
        system.Recorder.DelayOf = consumer => TimeSpan.FromMilliseconds(consumer == "slow" ? 120 : 0);

        // "fast" is done at once and trims every 10 s, "slow" needs at least 15 s.
        system.StartWorker(["fast", "slow"]);

        await system.ConsumedByAsync("fast", ids);
        Assert.NotEqual(ids.Count, ids.Count(id => system.Recorder.Count("slow", id) > 0));
        await system.ConsumedByAsync("slow", ids);
        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync(EventSystem.Stream) == 0, "events that are confirmed are gone");
    }

    [Fact]
    public async Task Two_workers_keep_the_events_of_a_group_without_a_consumer_for_7_days_and_count_the_loss_once()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await AddEventsAsync(database, 20, TimeSpan.FromDays(8));
        await AddEventsAsync(database, 30, TimeSpan.FromDays(3));
        // All consumers of these workers have confirmed everything, so only the group that is switched off has losses.
        foreach (var group in (string[])["search", "media-binding", "presence-acl"])
        {
            await database.StreamCreateConsumerGroupAsync(EventSystem.Stream, group, "$");
        }

        var off = $"off-{Cluster.NewId()}";
        await database.StreamCreateConsumerGroupAsync(EventSystem.Stream, off, "0-0");
        long lost = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, self) =>
        {
            if (instrument.Name == "chat_consumer_lost_total")
            {
                self.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                Interlocked.Add(ref lost, Equals(tag.Value, off) ? value : 0);
            }
        });
        listener.Start(); // Before the workers: they trim as soon as they are connected.

        system.StartWorker(["search"]);
        system.StartWorker(["search"]);
        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync(EventSystem.Stream) == 30, "only the expired events are gone");

        await Task.Delay(TimeSpan.FromSeconds(12), TestContext.Current.CancellationToken); // Every consumer trims again.
        Assert.Equal(30, await database.StreamLengthAsync(EventSystem.Stream));
        Assert.Equal(20, Interlocked.Read(ref lost));
    }

    [Fact]
    public async Task Worker_that_starts_while_Valkey_is_full_reads_what_is_waiting()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await using (var first = system.StartWorker(["search"]))
        {
            await system.InsertEventsAsync(1);
            await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        }

        var ids = await AddEventsAsync(database, 60, TimeSpan.Zero);
        await database.ExecuteAsync("CONFIG", "SET", "maxmemory", "1");

        system.StartWorker(["search"]);

        await system.ConsumedByAsync("search", ids);
    }

    [Theory]
    [InlineData(24 * 60 * 60, true)]
    [InlineData((24 * 60 * 60) + 1, false)]
    [InlineData(0, false)]
    [InlineData(-60, false)]
    public async Task Replay_takes_at_most_24_hours_and_refuses_before_it_changes_anything(int seconds, bool isAllowed)
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await system.InsertEventsAsync(2);
        await system.System.ExecuteAsync("UPDATE platform.outbox_events SET published_at = now()");
        var replay = new OutboxReplay(system.System.Api.Services.GetRequiredService<Npgsql.NpgsqlDataSource>());
        var until = TimeProvider.System.GetUtcNow().AddMinutes(1);

        if (isAllowed)
        {
            Assert.Equal(2, await RunAsync());
        }
        else
        {
            await Assert.ThrowsAsync<OutboxReplayRefusedException>(RunAsync);
        }

        Assert.Equal(
            isAllowed ? 2 : 0, await system.CountAsync("platform.outbox_events WHERE published_at IS NULL"));

        Task<int> RunAsync() => replay.RunAsync(until.AddSeconds(-seconds), until, TestContext.Current.CancellationToken);
    }

    /// <summary>As the relay would have added them at that time: the ID of an entry is its age.</summary>
    private static async Task<IReadOnlyList<Guid>> AddEventsAsync(IDatabase database, int count, TimeSpan age)
    {
        var first = (TimeProvider.System.GetUtcNow() - age).ToUnixTimeMilliseconds();
        var type = EventType.Parse(EventSystem.MessageCreated);
        var ids = Enumerable.Range(0, count).Select(_ => Cluster.NewId()).ToArray();
        await Task.WhenAll(ids.Select((id, index) => database.StreamAddAsync(
            EventSystem.Stream,
            "event",
            JsonSerializer.SerializeToUtf8Bytes(
                new CloudEvent<object>
                {
                    SpecVersion = "1.0",
                    Id = id,
                    Source = type.Source,
                    Type = type.Name,
                    Subject = id,
                    Time = (TimeProvider.System.GetUtcNow() - age).UtcDateTime,
                    DataContentType = "application/json",
                    DataSchema = type.DataSchema,
                    WorkspaceId = null,
                    TraceParent = null,
                    Data = new { n = 1 },
                },
                WireJson.Options),
            $"{first}-{index + 1}")));
        return ids;
    }
}
