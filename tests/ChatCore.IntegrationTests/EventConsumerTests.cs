using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0302: the consumer framework: groups, retries, dead letters (ADR-0014 §4, §6), including CE-02.</summary>
public sealed class EventConsumerTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private readonly ValkeyServer _valkey = new();

    public ValueTask InitializeAsync() => _valkey.InitializeAsync();

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    [Fact]
    public async Task Failing_event_goes_to_the_DLQ_after_10_attempts_while_the_others_flow()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await system.InsertEventsAsync(20);
        var ids = await system.OutboxIdsAsync();
        var poison = ids[3];
        system.Recorder.Fails = (consumer, received) => consumer == "search" && received.Id == poison;
        system.StartWorker(["search", "push"]);

        await system.ConsumedByAsync("search", [.. ids.Where(id => id != poison)]);
        await system.ConsumedByAsync("push", ids); // The failure of one consumer does not concern another.
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync("events:dlq:search") == 1, "the event is in the DLQ");

        Assert.Equal(10, system.Recorder.Attempts("search", poison));
        var letter = (await database.StreamRangeAsync("events:dlq:search")).Single();
        Assert.Contains(poison.ToString(), letter["event"].ToString(), StringComparison.Ordinal);
        Assert.Equal(10, (int)letter["attempts"]);
        Assert.Equal("InvalidOperationException", letter["error"]);
        Assert.Equal(0, (await database.StreamPendingAsync(EventSystem.Stream, "search")).PendingMessageCount);
        Assert.False(await database.KeyExistsAsync("events:dlq:push"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"specversion":"1.0","type":"chatcore.messaging.message.created.v1"}""")]
    public async Task Entry_that_is_not_a_valid_event_goes_to_the_DLQ_as_well(string body)
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await database.StreamAddAsync(EventSystem.Stream, "event", body);
        system.StartWorker(["search"]);
        await system.InsertEventsAsync(1);

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync("events:dlq:search") == 1, "the entry is in the DLQ");
    }

    [Fact]
    public async Task Events_behind_a_full_page_of_failing_ones_are_retried_too()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await system.InsertEventsAsync(130);
        var ids = await system.OutboxIdsAsync();
        var poison = ids.Take(60).ToHashSet();
        // The others fail once. Then they wait behind 60 older entries that go on failing.
        system.Recorder.Fails = (consumer, received) =>
            poison.Contains(received.Id) || system.Recorder.Attempts(consumer, received.Id) < 2;
        system.StartWorker(["search"], ("Events:RetryBaseMilliseconds", "100"));

        await system.ConsumedByAsync("search", [.. ids.Where(id => !poison.Contains(id))]);

        // The failing ones are still far from their tenth attempt (100 ms doubled eight times is 25 s).
        Assert.All(poison, id => Assert.InRange(system.Recorder.Attempts("search", id), 1, 9));
    }

    [Fact]
    public async Task Events_waiting_behind_slow_ones_are_not_taken_over_from_a_healthy_worker()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await system.InsertEventsAsync(30);
        system.Recorder.Delay = TimeSpan.FromMilliseconds(250); // 7.5 s for the batch, with a handler timeout of 1 s.
        system.StartWorker(["search"], ("Events:HandlerTimeoutSeconds", "1"));
        system.StartWorker(["search"], ("Events:HandlerTimeoutSeconds", "1"));
        var ids = await system.OutboxIdsAsync();

        await system.ConsumedByAsync("search", ids);

        Assert.All(ids, id => Assert.Equal(1, system.Recorder.Attempts("search", id)));
    }

    [Fact]
    public async Task Failure_of_the_database_uses_up_no_attempts()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        await system.InsertEventsAsync(1);
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        // The consumer cannot look up processed events; its relay still works.
        await system.System.ExecuteAsync("ALTER TABLE platform.processed_events RENAME TO away");
        await system.InsertEventsAsync(5);
        await Task.Delay(8_000, TestContext.Current.CancellationToken); // Ten attempts would take 5 s.
        await using var connection = await _valkey.ConnectAsync();
        Assert.False(await connection.GetDatabase().KeyExistsAsync("events:dlq:search"));

        await system.System.ExecuteAsync("ALTER TABLE platform.away RENAME TO processed_events");

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
    }

    [Fact]
    public async Task Dead_letters_and_events_older_than_their_retention_disappear_without_new_ones()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        var now = TimeProvider.System.GetUtcNow();
        await database.StreamAddAsync("events:dlq:search", "event", "old", $"{now.AddDays(-31).ToUnixTimeMilliseconds()}-0");
        await database.StreamAddAsync("events:dlq:search", "event", "recent", $"{now.AddDays(-29).ToUnixTimeMilliseconds()}-0");
        await database.StreamAddAsync(EventSystem.Stream, "event", "old", $"{now.AddDays(-8).ToUnixTimeMilliseconds()}-0");

        system.StartWorker(["search"]);

        await EventSystem.EventuallyAsync(
            async () => await database.StreamLengthAsync("events:dlq:search") is 1 or 2
                && (await database.StreamRangeAsync("events:dlq:search")).All(entry => entry["event"] != "old")
                && await database.StreamLengthAsync(EventSystem.Stream) == 0,
            "old entries are gone"); // The unreadable old entry may add a dead letter of its own first.
    }

    [Fact]
    public async Task Log_of_a_failure_contains_no_text_of_the_exception()
    {
        var log = new StringWriter();
        var original = Console.Out;
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.Recorder.Fails = (consumer, received) => system.Recorder.Attempts(consumer, received.Id) < 2;
        Console.SetOut(TextWriter.Synchronized(log));
        try
        {
            system.StartWorker(["search"]);
            await system.InsertEventsAsync(1);
            await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
            await EventSystem.EventuallyAsync(
                () => Task.FromResult(log.ToString().Contains("failed on event", StringComparison.Ordinal)), "it is logged");
        }
        finally
        {
            Console.SetOut(original);
        }

        // An exception may repeat what the consumer was working on (NFR-030).
        Assert.Contains("InvalidOperationException", log.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("The test wants this event to fail", log.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Event_that_fails_a_few_times_is_handled_in_the_end()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.Recorder.Fails = (consumer, received) => system.Recorder.Attempts(consumer, received.Id) < 4;
        system.StartWorker(["search"]);
        await system.InsertEventsAsync(5);
        var ids = await system.OutboxIdsAsync();

        await system.ConsumedByAsync("search", ids);

        Assert.All(ids, id => Assert.Equal(4, system.Recorder.Attempts("search", id)));
        await using var connection = await _valkey.ConnectAsync();
        Assert.False(await connection.GetDatabase().KeyExistsAsync("events:dlq:search"));
    }

    [Theory]
    [InlineData("group")]
    [InlineData("stream")]
    public async Task Consumer_creates_its_group_again_when_it_is_gone(string lost)
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        await system.InsertEventsAsync(3);
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();

        if (lost == "group")
        {
            await database.StreamDeleteConsumerGroupAsync(EventSystem.Stream, "search");
        }
        else
        {
            await database.KeyDeleteAsync(EventSystem.Stream);
        }

        await system.InsertEventsAsync(3);
        var ids = await system.OutboxIdsAsync();

        await system.ConsumedByAsync("search", ids);
        Assert.All(ids, id => Assert.Equal(1, system.Recorder.Count("search", id)));
    }

    [Fact]
    public async Task Events_left_by_a_consumer_that_died_are_taken_over()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        await using var connection = await _valkey.ConnectAsync();
        var database = connection.GetDatabase();
        await database.StreamCreateConsumerGroupAsync(EventSystem.Stream, "search", "0-0");
        // Publishes, but has no consumer, so the test can play the consumer that dies.
        system.StartWorker([]);
        await system.InsertEventsAsync(5);
        RedisValue[] taken = [];
        await EventSystem.EventuallyAsync(
            async () =>
            {
                var entries = await database.StreamReadGroupAsync(EventSystem.Stream, "search", "dead", ">", 10);
                taken = [.. taken, .. entries.Select(entry => entry.Id)];
                return taken.Length == 5;
            },
            "the consumer that dies has the events");

        system.StartWorker(["search"], ("Events:HandlerTimeoutSeconds", "1"));

        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());
        await EventSystem.EventuallyAsync(
            async () => (await database.StreamPendingAsync(EventSystem.Stream, "search")).PendingMessageCount == 0,
            "nothing is pending");
    }

    [Fact]
    public async Task Two_workers_share_the_events_of_a_group_and_handle_each_once()
    {
        await using var system = await EventSystem.StartAsync(postgreSql, _valkey);
        system.StartWorker(["search"]);
        system.StartWorker(["search"]);

        await system.InsertEventsAsync(500);

        var ids = await system.OutboxIdsAsync();
        await system.ConsumedByAsync("search", ids);
        Assert.All(ids, id => Assert.Equal(1, system.Recorder.Count("search", id)));
    }
}
