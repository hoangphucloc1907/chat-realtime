using System.Runtime.ExceptionServices;
using ChatCore.Platform.Data;
using ChatCore.Platform.Outbox;
using StackExchange.Redis;

namespace ChatCore.Platform.Events;

/// <summary>Redis Streams. Has a connection of its own, because WAIT and WAITAOF block it.</summary>
internal sealed class ValkeyEventBus : IEventBus, IAsyncDisposable
{
    public const string Field = "event";
    private readonly Lazy<IConnectionMultiplexer> _connection;
    private readonly OutboxOptions _options;
    private readonly OutboxMetrics _metrics;
    private readonly TimeProvider _time;

    public ValkeyEventBus(ValkeyConnections connections, OutboxOptions options, OutboxMetrics metrics, TimeProvider time)
    {
        _options = options;
        _metrics = metrics;
        _time = time;
        _connection = new Lazy<IConnectionMultiplexer>(() => connections.Connect(configuration =>
        {
            configuration.ClientName = "outbox-relay";
            configuration.AsyncTimeout = options.ConfirmTimeoutMilliseconds + 5_000;
            configuration.AllowAdmin = true; // For CLIENT ID.
        }));
    }

    public async Task PublishAsync(IReadOnlyList<SerializedEvent> events, CancellationToken cancellationToken)
    {
        if (events.Count == 0)
        {
            return;
        }

        var database = _connection.Value.GetDatabase();
        var connectionId = await GetConnectionIdAsync(database, cancellationToken);
        RedisServerException? refused = null;
        var added = await Task.WhenAll(events.Select(AddAsync)).WaitAsync(cancellationToken);
        if (refused is not null)
        {
            // Valkey is full and has taken only some of them. The caller publishes all of them again, so without this the
            // copies would take all the room that trimming makes, and the batch would never fit.
            await Task.WhenAll(events.Zip(added).Where(item => !item.Second.IsNull).GroupBy(item => item.First.Stream)
                    .Select(stream => database.StreamDeleteAsync(stream.Key, [.. stream.Select(item => item.Second)])))
                .WaitAsync(cancellationToken);
            ExceptionDispatchInfo.Throw(refused);
        }

        try
        {
            await ConfirmAsync(database, connectionId, (events[^1].Stream, (string)added[^1]!), cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            throw new EventNotConfirmedException("The confirmation failed", exception);
        }

        async Task<RedisValue> AddAsync(SerializedEvent item)
        {
            try
            {
                // Without MINID: only the consumers know what was confirmed, so only they trim (ADR-0032 §3).
                return (RedisValue)await database.ExecuteAsync(
                    "XADD", (RedisKey)item.Stream, "*", Field, (RedisValue)item.Body);
            }
            catch (RedisServerException exception)
            {
                refused = exception;
                return RedisValue.Null;
            }
        }
    }

    private async Task ConfirmAsync(
        IDatabase database, long connectionId, (string Stream, string Id) last, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        var confirmed = _options.Replicas > 0
            ? (int)await database.ExecuteAsync("WAIT", _options.Replicas, _options.ConfirmTimeoutMilliseconds)
                .WaitAsync(cancellationToken) >= _options.Replicas
            : (int)(await database.ExecuteAsync("WAITAOF", 1, 0, _options.ConfirmTimeoutMilliseconds)
                .WaitAsync(cancellationToken))[0] >= 1;
        _metrics.RecordConfirmation(_time.GetElapsedTime(started));
        if (!confirmed)
        {
            throw new EventNotConfirmedException("The events were not confirmed in time");
        }

        // Both commands speak only for writes of their own connection. If the client had reconnected after the last
        // XADD, they would have confirmed nothing and still succeeded. Another connection has another ID, except when
        // the server restarted and counts from the start again; then the last entry shows whether it kept the events.
        var found = await database.StreamRangeAsync(last.Stream, last.Id, last.Id).WaitAsync(cancellationToken);
        if (await GetConnectionIdAsync(database, cancellationToken) != connectionId || found.Length == 0)
        {
            throw new EventNotConfirmedException("The connection changed before the events were confirmed");
        }
    }

    private static async Task<long> GetConnectionIdAsync(IDatabase database, CancellationToken cancellationToken) =>
        (long)await database.ExecuteAsync("CLIENT", "ID").WaitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated)
        {
            await _connection.Value.DisposeAsync();
        }
    }
}

/// <summary>The events are on the stream, but may still be lost when the server crashes.</summary>
internal sealed class EventNotConfirmedException(string message, Exception? inner = null) : Exception(message, inner);
