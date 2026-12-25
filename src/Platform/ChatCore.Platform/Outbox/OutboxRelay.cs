using System.Text.Json;
using ChatCore.Platform.Events;
using ChatCore.Platform.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ChatCore.Platform.Outbox;

/// <summary>
/// Moves events from the outbox to the event bus (ADR-0014 §2). One relay is active at a time: the one that holds an
/// advisory lock. All its database work uses the connection that holds the lock, so a relay that loses the lock also
/// loses the ability to mark events. An event is marked only after the bus has confirmed it; whatever goes wrong before
/// that leads to a second publication, never to a lost event. A relay that gets the lock first publishes the last seconds
/// of the outbox again, because a crash of the host loses events that the bus had confirmed (ADR-0027).
/// </summary>
internal sealed partial class OutboxRelay(
    NpgsqlDataSource dataSource,
    IEventBus bus,
    OutboxMetrics metrics,
    TimeProvider time,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    private const int BatchSize = 500;
    private const string EventColumns =
        "id, type, aggregate_id, occurred_at, workspace_id, traceparent, payload, stream";

    // Any constant works, as long as nothing else in this database uses it (the migrator uses 7265001).
    private const long LockId = 7_265_002;

    // An assumption of ADR-0027: about five times the 2 s for which Valkey may postpone a write to disk.
    private static readonly TimeSpan _replayInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _standbyInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _measureInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _errorDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _maxErrorDelay = TimeSpan.FromMinutes(1);
    private DateTimeOffset _nextMeasurement;
    private int _roundsWithCopiesInARow;
    private bool _hasReplayed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = _standbyInterval;
            try
            {
                await RelayWhileLockedAsync(stoppingToken);
                // Another relay is active and reports the backlog.
                metrics.Unpublished = 0;
                metrics.OldestAge = TimeSpan.Zero;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27): the relay always tries again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogFailed(logger, exception);
                // Unconfirmed events are on the stream already, and every attempt adds them once more; so does the
                // replay at the start of every attempt. Growing pauses keep the copies from filling the memory of Valkey
                // while, for example, a replica is down.
                _roundsWithCopiesInARow =
                    exception is EventNotConfirmedException || _hasReplayed ? _roundsWithCopiesInARow + 1 : 0;
                wait = _errorDelay * Math.Pow(2, Math.Min(Math.Max(_roundsWithCopiesInARow - 1, 0), 10));
                wait = wait < _maxErrorDelay ? wait : _maxErrorDelay;
            }

            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>Returns at once when another relay holds the lock.</summary>
    private async Task RelayWhileLockedAsync(CancellationToken cancellationToken)
    {
        _hasReplayed = false;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var acquire = new NpgsqlCommand($"SELECT pg_try_advisory_lock({LockId})", connection))
        {
            if (await acquire.ExecuteScalarAsync(cancellationToken) is not true)
            {
                return;
            }
        }

        try
        {
            LogActive(logger);
            await RelayAsync(connection, cancellationToken);
        }
        finally
        {
            await ReleaseAsync(connection);
        }
    }

    private async Task RelayAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        // Any command on the connection can receive a notification, not only WaitAsync.
        var isNotified = false;
        connection.Notification += (_, _) => isNotified = true;
        // Before the first read, so that an event committed in between still wakes the relay.
        await using (var listen = new NpgsqlCommand($"LISTEN {OutboxSignal.Channel}", connection))
        {
            await listen.ExecuteNonQueryAsync(cancellationToken);
        }

        // First, because publishing throws while Valkey is away, and that is when the backlog matters.
        await MeasureAsync(connection, cancellationToken);
        await ReplayAsync(connection, cancellationToken);
        while (true)
        {
            isNotified = false;
            await MeasureAsync(connection, cancellationToken);
            var published = await PublishBatchAsync(connection, cancellationToken);
            _roundsWithCopiesInARow = 0;
            if (published < BatchSize && !isNotified)
            {
                // The interval covers events that were committed after their signal.
                await connection.WaitAsync(_pollInterval, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Npgsql resets a pooled connection only when it is used again. Until then the session would keep the lock, and no
    /// relay could run.
    /// </summary>
    private static async Task ReleaseAsync(NpgsqlConnection connection)
    {
        try
        {
            await using var release = new NpgsqlCommand("SELECT pg_advisory_unlock_all(); UNLISTEN *", connection);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            // The connection is broken, so the server has ended the session and released the lock.
        }
    }

    /// <summary>
    /// Publishes again what was published in the last seconds before the previous relay stopped (ADR-0027). Counted back
    /// from the last publication and not from now, because the system may have been off for hours. The events stay marked
    /// all the time, and get their new time together, after the last batch: a round that fails anywhere changes nothing,
    /// so the next one finds the same interval. Marking batch by batch, or resetting them to NULL, would move it.
    /// </summary>
    private async Task ReplayAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var ids = new List<Guid>();
        await using (var select = new NpgsqlCommand(
            """
            SELECT id FROM platform.outbox_events
             WHERE published_at >= (SELECT max(published_at) FROM platform.outbox_events) - @interval
             ORDER BY id
            """,
            connection))
        {
            select.Parameters.AddWithValue("interval", _replayInterval);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        foreach (var batch in ids.Chunk(BatchSize))
        {
            await using var select = new NpgsqlCommand(
                $"SELECT {EventColumns} FROM platform.outbox_events WHERE id = ANY(@ids) ORDER BY id", connection);
            select.Parameters.AddWithValue("ids", batch);
            var (_, events) = await ReadEventsAsync(select, cancellationToken);
            await bus.PublishAsync(events, cancellationToken);
            _hasReplayed = true;
            metrics.CountReplayed(events.Count);
        }

        if (ids.Count > 0)
        {
            await MarkPublishedAsync(connection, ids, cancellationToken);
            LogReplayed(logger);
        }
    }

    private async Task<int> PublishBatchAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        // No position is remembered: a transaction that commits late, with an ID older than events that are already
        // published, is found by the next read (RV-007).
        await using var select = new NpgsqlCommand(
            $"""
            SELECT {EventColumns}
              FROM platform.outbox_events
             WHERE published_at IS NULL
             ORDER BY id
             LIMIT {BatchSize}
            """,
            connection);
        var (ids, events) = await ReadEventsAsync(select, cancellationToken);
        if (events.Count == 0)
        {
            return 0;
        }

        var started = time.GetTimestamp();
        await bus.PublishAsync(events, cancellationToken);
        await MarkPublishedAsync(connection, ids, cancellationToken);
        metrics.RecordBatch(events.Count, time.GetElapsedTime(started));
        return events.Count;
    }

    private static async Task<(List<Guid> Ids, List<SerializedEvent> Events)> ReadEventsAsync(
        NpgsqlCommand select, CancellationToken cancellationToken)
    {
        var ids = new List<Guid>();
        var events = new List<SerializedEvent>();
        await using var reader = await select.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetGuid(0));
            events.Add(new SerializedEvent(reader.GetString(7), ToCloudEvent(reader)));
        }

        return (ids, events);
    }

    /// <summary>One statement, so either all of the events are marked or none.</summary>
    private static async Task MarkPublishedAsync(
        NpgsqlConnection connection, List<Guid> ids, CancellationToken cancellationToken)
    {
        await using var update = new NpgsqlCommand(
            "UPDATE platform.outbox_events SET published_at = now() WHERE id = ANY(@ids)", connection);
        update.Parameters.AddWithValue("ids", ids);
        if (ids.Count > BatchSize)
        {
            // The replay after a relay that was working off a backlog (RB-06). With the usual 30 s every attempt could
            // fail at the same point, and nothing new would ever be published.
            update.CommandTimeout = 300;
        }

        await update.ExecuteNonQueryAsync(cancellationToken);
    }

    private static byte[] ToCloudEvent(NpgsqlDataReader row)
    {
        var type = EventType.Parse(row.GetString(1));
        using var payload = JsonDocument.Parse(row.GetString(6));
        return JsonSerializer.SerializeToUtf8Bytes(
            new CloudEvent<JsonElement>
            {
                SpecVersion = "1.0",
                Id = row.GetGuid(0),
                Source = type.Source,
                Type = type.Name,
                Subject = row.GetGuid(2),
                Time = row.GetDateTime(3),
                DataContentType = "application/json",
                DataSchema = type.DataSchema,
                WorkspaceId = row.IsDBNull(4) ? null : row.GetGuid(4),
                TraceParent = row.IsDBNull(5) ? null : row.GetString(5),
                Data = payload.RootElement,
            },
            WireJson.Options);
    }

    private async Task MeasureAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (time.GetUtcNow() < _nextMeasurement)
        {
            return;
        }

        _nextMeasurement = time.GetUtcNow() + _measureInterval;
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*), COALESCE(extract(epoch FROM now() - min(occurred_at)), 0)::float8
              FROM platform.outbox_events WHERE published_at IS NULL
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        metrics.Unpublished = reader.GetInt64(0);
        metrics.OldestAge = TimeSpan.FromSeconds(reader.GetDouble(1));
    }

    [LoggerMessage(LogLevel.Information, "This process relays the outbox now")]
    private static partial void LogActive(ILogger logger);

    [LoggerMessage(LogLevel.Information, "The last seconds of the outbox before the takeover were published again")]
    private static partial void LogReplayed(ILogger logger);

    [LoggerMessage(LogLevel.Warning, "Relaying the outbox was interrupted; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
