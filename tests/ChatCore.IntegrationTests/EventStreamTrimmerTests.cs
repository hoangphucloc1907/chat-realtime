using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using ChatCore.Platform.Events;
using ChatCore.Platform.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0316: which entries of an event stream are deleted, and which losses are counted (ADR-0032).</summary>
public sealed class EventStreamTrimmerTests(OwnValkeyServer valkey) : IClassFixture<OwnValkeyServer>, IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private readonly string _stream = $"events:test-{Cluster.NewId()}";
    private readonly Losses _losses = new();
    private ConnectionMultiplexer _connection = null!;
    private IDatabase _database = null!;
    private EventStreamTrimmer _trimmer = null!;

    public async ValueTask InitializeAsync()
    {
        _connection = await valkey.ConnectAsync();
        _database = _connection.GetDatabase();
        _trimmer = _losses.CreateTrimmer(_now);
    }

    public async ValueTask DisposeAsync()
    {
        _losses.Dispose();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Confirmed_events_stay_for_exactly_24_hours()
    {
        await AddAsync("old", TimeSpan.FromHours(24) + TimeSpan.FromMilliseconds(1));
        await AddAsync("edge", TimeSpan.FromHours(24));
        await AddAsync("new", TimeSpan.FromHours(1));
        await ConfirmAsync("search", 3);

        await _trimmer.TrimAsync(_database, _stream);

        Assert.Equal(["edge", "new"], await RemainingAsync());
        Assert.Empty(_losses.Counted);
    }

    [Fact]
    public async Task Events_that_no_group_has_confirmed_stay_for_exactly_7_days_and_are_counted_afterwards()
    {
        await AddAsync("old", TimeSpan.FromDays(7) + TimeSpan.FromMilliseconds(1));
        await AddAsync("edge", TimeSpan.FromDays(7));
        await AddAsync("new", TimeSpan.FromHours(1));
        await CreateGroupAsync("search");

        await _trimmer.TrimAsync(_database, _stream);

        Assert.Equal(["edge", "new"], await RemainingAsync());
        Assert.Equal([("search", 1)], _losses.Counted);
        var entry = Assert.Single(_losses.Log);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains(_stream, entry.Text, StringComparison.Ordinal);
        Assert.Contains("search", entry.Text, StringComparison.Ordinal);
        Assert.Contains("1 event", entry.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-content", entry.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("never read")]
    [InlineData("read half")]
    [InlineData("has one in work")]
    public async Task Group_that_is_behind_holds_back_what_it_has_not_confirmed_and_nothing_before_it(string state)
    {
        await AddAsync("first", TimeSpan.FromDays(3));
        await AddAsync("second", TimeSpan.FromDays(2));
        await AddAsync("third", TimeSpan.FromHours(25));
        await ConfirmAsync("fast", 3);
        await CreateGroupAsync("slow"); // Nobody runs it, as when its flag is off.
        if (state == "read half")
        {
            await ConfirmAsync("slow", 1);
        }
        else if (state == "has one in work")
        {
            await ConfirmAsync("slow", 1);
            await ReadAsync("slow", 1); // "second"
            var third = await ReadAsync("slow", 1);
            await _database.StreamAcknowledgeAsync(_stream, "slow", third);
        }

        await _trimmer.TrimAsync(_database, _stream);

        Assert.Equal(
            state == "never read" ? ["first", "second", "third"] : ["second", "third"], await RemainingAsync());
        Assert.Empty(_losses.Counted);
    }

    [Fact]
    public async Task After_7_days_every_group_is_counted_for_what_it_has_missed()
    {
        foreach (var (name, days) in ((string, int)[])[("a", 12), ("b", 11), ("c", 10), ("d", 9), ("e", 8), ("f", 2)])
        {
            await AddAsync(name, TimeSpan.FromDays(days));
        }

        await ConfirmAsync("done", 6);
        await CreateGroupAsync("never-read");
        await ConfirmAsync("behind", 2);
        await ConfirmAsync("in-work", 1);
        await ReadAsync("in-work", 2); // "b" and "c"; it has not read "d" and "e".
        await ReadAsync("in-work-to-the-end", 6);
        var inOrder = (await _database.StreamRangeAsync(_stream)).Select(entry => entry.Id).ToArray();
        await _database.StreamAcknowledgeAsync(_stream, "in-work-to-the-end", [inOrder[0], inOrder[2]]);

        await _trimmer.TrimAsync(_database, _stream);
        await _trimmer.TrimAsync(_database, _stream); // What is gone is not counted again, although it is still pending.

        Assert.Equal(["f"], await RemainingAsync());
        Assert.Equal(
            [("behind", 3), ("in-work", 4), ("in-work-to-the-end", 3), ("never-read", 5)], _losses.Counted);
    }

    [Fact]
    public async Task Pending_entry_that_is_gone_deletes_nothing_unread_and_keeps_nothing_for_more_than_7_days()
    {
        await AddAsync("gone", TimeSpan.FromDays(9));
        await AddAsync("expired", TimeSpan.FromDays(8));
        await AddAsync("unread", TimeSpan.FromDays(2));
        await AddAsync("new", TimeSpan.FromHours(1));
        var gone = await ReadAsync("search", 1);
        await _database.StreamDeleteAsync(_stream, gone);
        var expired = await ReadAsync("search", 1);
        await _database.StreamAcknowledgeAsync(_stream, "search", expired);

        await _trimmer.TrimAsync(_database, _stream);

        Assert.Equal(["unread", "new"], await RemainingAsync());
        Assert.Empty(_losses.Counted); // Whoever deleted it, it was not the trimmer.
    }

    [Fact]
    public async Task Stream_without_a_group_keeps_24_hours_and_a_missing_stream_is_not_created()
    {
        await _trimmer.TrimAsync(_database, _stream);
        Assert.False(await _database.KeyExistsAsync(_stream));
        await AddAsync("old", TimeSpan.FromHours(25));
        await AddAsync("new", TimeSpan.FromHours(23));

        await _trimmer.TrimAsync(_database, _stream);

        Assert.Equal(["new"], await RemainingAsync());
        Assert.Empty(_losses.Counted);
    }

    [Fact]
    public async Task More_than_a_page_of_pending_entries_is_counted()
    {
        await AddManyAsync(2_500, TimeSpan.FromDays(8));
        await ReadAsync("search", 2_300);

        await _trimmer.TrimAsync(_database, _stream);

        Assert.Empty(await RemainingAsync());
        Assert.Equal([("search", 2_500)], _losses.Counted);
    }

    [Fact]
    public async Task Workers_that_trim_at_the_same_time_count_every_loss_once()
    {
        const int Events = 2_000;
        await AddManyAsync(Events, TimeSpan.FromDays(8));
        await CreateGroupAsync("unread");
        await ReadAsync("pending", Events);
        await using var other = await valkey.ConnectAsync();

        // Each round expires 100 more.
        await Task.WhenAll(((IDatabase[])[_database, other.GetDatabase()]).Select(async database =>
        {
            for (var round = 1; round <= Events / 100; round++)
            {
                var trimmer = _losses.CreateTrimmer(_now.AddDays(-1).AddMilliseconds(round * 100));
                await trimmer.TrimAsync(database, _stream);
            }
        }));

        Assert.Empty(await RemainingAsync());
        Assert.Equal([("pending", Events), ("unread", Events)], _losses.Counted);
    }

    /// <summary>
    /// What a group has confirmed follows from two numbers of Valkey. If another worker reads between the two, an entry
    /// that was just delivered must not look confirmed.
    /// </summary>
    [Fact]
    public async Task Event_that_is_delivered_while_the_stream_is_trimmed_is_not_deleted()
    {
        const int Events = 1_500;
        await AddManyAsync(Events, TimeSpan.FromDays(2));
        await CreateGroupAsync("search");
        await using var other = await valkey.ConnectAsync();
        var isDone = false;
        var trimming = Task.Run(
            async () =>
            {
                while (!Volatile.Read(ref isDone))
                {
                    await _trimmer.TrimAsync(other.GetDatabase(), _stream);
                }
            },
            TestContext.Current.CancellationToken);
        var lost = 0;

        for (var index = 0; index < Events; index++)
        {
            var id = Assert.Single(await ReadAsync("search", 1));
            lost += (await _database.StreamRangeAsync(_stream, id, id)).Length == 1 ? 0 : 1;
            await _database.StreamAcknowledgeAsync(_stream, "search", id);
        }

        Volatile.Write(ref isDone, true);
        await trimming;
        Assert.Equal(0, lost);
        await _trimmer.TrimAsync(_database, _stream);
        Assert.Empty(await RemainingAsync());
    }

    [Fact]
    public async Task Stream_is_trimmed_when_Valkey_is_full()
    {
        await AddAsync("old", TimeSpan.FromHours(25));
        await ConfirmAsync("search", 1);
        await _database.ExecuteAsync("CONFIG", "SET", "maxmemory", "1");
        try
        {
            await Assert.ThrowsAsync<RedisServerException>(() => AddAsync("refused", TimeSpan.Zero));

            await _trimmer.TrimAsync(_database, _stream);

            Assert.Empty(await RemainingAsync());
        }
        finally
        {
            await _database.ExecuteAsync("CONFIG", "SET", "maxmemory", "0");
        }
    }

    private Task<RedisValue> AddAsync(string name, TimeSpan age) => _database.StreamAddAsync(
        _stream, [new("name", name), new("event", "secret-content")], $"{(_now - age).ToUnixTimeMilliseconds()}-0");

    /// <summary>One every millisecond, the first one with this age.</summary>
    private Task<RedisValue[]> AddManyAsync(int count, TimeSpan age) => Task.WhenAll(Enumerable.Range(0, count).Select(index =>
        AddAsync($"{index}", age - TimeSpan.FromMilliseconds(index))));

    private async Task CreateGroupAsync(string group)
    {
        try
        {
            await _database.StreamCreateConsumerGroupAsync(_stream, group, "0-0");
        }
        catch (RedisServerException exception) when (exception.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
        {
            // The test has used it before.
        }
    }

    private async Task<RedisValue[]> ReadAsync(string group, int count)
    {
        await CreateGroupAsync(group);
        return [.. (await _database.StreamReadGroupAsync(_stream, group, "a-worker", ">", count)).Select(entry => entry.Id)];
    }

    private async Task ConfirmAsync(string group, int count) =>
        await _database.StreamAcknowledgeAsync(_stream, group, await ReadAsync(group, count));

    private async Task<string[]> RemainingAsync() =>
        [.. (await _database.StreamRangeAsync(_stream)).Select(entry => (string)entry["name"]!)];

    /// <summary>What trimmers have counted and logged.</summary>
    private sealed class Losses : ILogger<EventStreamTrimmer>, IDisposable
    {
        private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<(string Group, long Count)> _counted = new();
        private readonly ConsumerMetrics _metrics;

        public Losses()
        {
            var meters = _services.GetRequiredService<IMeterFactory>();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "chat_consumer_lost_total" && ReferenceEquals(instrument.Meter.Scope, meters))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
                _counted.Enqueue(((string)tags.ToArray().Single(tag => tag.Key == "group").Value!, value)));
            _listener.Start();
            _metrics = new ConsumerMetrics(meters);
        }

        public ConcurrentQueue<(LogLevel Level, string Text)> Log { get; } = new();

        public (string Group, long Count)[] Counted =>
        [
            .. _counted.GroupBy(loss => loss.Group).OrderBy(losses => losses.Key, StringComparer.Ordinal)
                .Select(losses => (losses.Key, losses.Sum(loss => loss.Count))),
        ];

        public EventStreamTrimmer CreateTrimmer(DateTimeOffset now) => new(_metrics, new FixedTime(now), this);

        void ILogger.Log<TState>(
            LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format) =>
            // As our logs are written: a value that is not on the allowlist stays a placeholder.
            Log.Enqueue((level, LogFields.Render(
                typeof(EventStreamTrimmer).FullName!,
                format(state, exception),
                state as IEnumerable<KeyValuePair<string, object?>>)));

        bool ILogger.IsEnabled(LogLevel level) => true;

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        public void Dispose()
        {
            _listener.Dispose();
            _services.Dispose();
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

/// <summary>A server for one test class: the workers of other classes trim the event streams of the shared one.</summary>
public sealed class OwnValkeyServer : ValkeyServer;
