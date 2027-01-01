using System.Collections.Concurrent;
using System.Text.Json;
using ChatCore.Platform.Events;
using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>An api without gateways and any number of workers, on a Valkey server of their own.</summary>
public sealed class EventSystem(PostgreSqlFixture postgreSql, ValkeyServer valkey) : IAsyncDisposable
{
    public const string Stream = "events:messaging";
    public const string MessageCreated = "chatcore.messaging.message.created.v1";
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(40);
    private readonly TestSystem _system = new(postgreSql, valkey);

    public TestSystem System => _system;

    public Recorder Recorder { get; } = new();

    public static async Task<EventSystem> StartAsync(PostgreSqlFixture postgreSql, ValkeyServer valkey)
    {
        var system = new EventSystem(postgreSql, valkey);
        await system._system.InitializeAsync();
        return system;
    }

    /// <summary>
    /// A worker whose consumers write to <see cref="Recorder"/>; retries wait 10 ms instead of 1 s. Without the consumers of
    /// Analytics and Messaging, because most events of these tests are not real messages.
    /// </summary>
    public RoleHost StartWorker(string[] consumers, params (string Key, string Value)[] settings) =>
        _system.Start(
            "worker",
            services =>
            {
                foreach (var consumer in consumers)
                {
                    services.AddEventConsumer(
                        consumer,
                        _ => new RecordingConsumer(consumer, Recorder),
                        events => events.On<JsonElement>(MessageCreated));
                }
            },
            [("Events:RetryBaseMilliseconds", "10"), ("Features:analytics.consumer", "false"), ("Features:messaging.fanout_repair", "false"), ("Features:presence.status", "false"), .. settings]);

    public async Task<IReadOnlyList<Guid>> OutboxIdsAsync()
    {
        await using var connection = new NpgsqlConnection(_system.AdminConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT id FROM platform.outbox_events ORDER BY id", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Writes events straight into the outbox, as if their transactions had just been committed.</summary>
    public Task InsertEventsAsync(int count) => _system.ExecuteAsync($$"""
        INSERT INTO platform.outbox_events (id, aggregate_type, aggregate_id, type, stream, payload)
        SELECT uuidv7(), 'conversation', gen_random_uuid(), '{{MessageCreated}}', '{{Stream}}', '{"n": 1}'
          FROM generate_series(1, {{count}});
        NOTIFY outbox
        """);

    public Task<long> CountAsync(string condition) =>
        PostgreSqlFixture.QueryAsync<long>(
            _system.AdminConnectionString,
            $"SELECT count(*) FROM {condition}",
            TestContext.Current.CancellationToken);

    public static async Task EventuallyAsync(Func<Task<bool>> condition, string expectation, int? seconds = null)
    {
        var deadline = TimeProvider.System.GetUtcNow() + (seconds is { } limit ? TimeSpan.FromSeconds(limit) : _timeout);
        while (!await condition())
        {
            Assert.True(TimeProvider.System.GetUtcNow() < deadline, $"Timed out waiting until {expectation}");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    public Task ConsumedByAsync(string consumer, IReadOnlyCollection<Guid> ids) =>
        EventuallyAsync(
            () => Task.FromResult(ids.All(id => Recorder.Count(consumer, id) > 0)),
            $"{consumer} has handled {ids.Count} events");

    public ValueTask DisposeAsync() => _system.DisposeAsync();
}

/// <summary>What the consumers of a test have handled, and which events they should fail on.</summary>
public sealed class Recorder
{
    private readonly ConcurrentQueue<(string Consumer, CloudEvent<JsonElement> Event)> _handled = new();
    private readonly ConcurrentDictionary<(string Consumer, Guid Id), int> _attempts = new();

    public TimeSpan Delay { get; set; }

    /// <summary>For consumers that are not equally fast; otherwise <see cref="Delay"/>.</summary>
    public Func<string, TimeSpan>? DelayOf { get; set; }

    public Func<string, CloudEvent<JsonElement>, bool> Fails { get; set; } = (_, _) => false;

    public IReadOnlyCollection<(string Consumer, CloudEvent<JsonElement> Event)> Handled => _handled;

    public int Count(string consumer, Guid id) =>
        _handled.Count(handled => handled.Consumer == consumer && handled.Event.Id == id);

    public int Attempts(string consumer, Guid id) => _attempts.GetValueOrDefault((consumer, id));

    public void Handle(string consumer, CloudEvent<JsonElement> received)
    {
        _attempts.AddOrUpdate((consumer, received.Id), 1, (_, count) => count + 1);
        if (Fails(consumer, received))
        {
            throw new InvalidOperationException("The test wants this event to fail");
        }

        _handled.Enqueue((consumer, received));
    }
}

public sealed class RecordingConsumer(string name, Recorder recorder) : IEventConsumer<JsonElement>
{
    public async Task HandleAsync(CloudEvent<JsonElement> received, CancellationToken cancellationToken)
    {
        await Task.Delay(recorder.DelayOf?.Invoke(name) ?? recorder.Delay, cancellationToken);
        recorder.Handle(name, received);
    }
}
