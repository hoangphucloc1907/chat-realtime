using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ChatCore.Platform.Data;
using ChatCore.Platform.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ChatCore.Platform.Events;

/// <summary>
/// Runs one consumer as a Redis Streams consumer group (ADR-0014 §4, §6). An entry is acknowledged only after it was
/// handled, so until then it stays in the pending list of the group. A failed entry is tried again from there with
/// growing pauses, and an entry of a process that died is taken over from there. Has a connection of its own, because
/// XREADGROUP BLOCK holds it up.
/// </summary>
internal sealed partial class ValkeyConsumerGroup(
    ConsumerDefinition definition,
    ValkeyConnections connections,
    ProcessedEvents processed,
    ConsumerMetrics metrics,
    EventStreamTrimmer trimmer,
    EventsOptions options,
    TimeProvider time,
    ILogger<ValkeyConsumerGroup> logger) : BackgroundService
{
    private const int MaxAttempts = 10;
    private const int BatchSize = 50;
    private const int MaxBlockMilliseconds = 1_000;

    // A script, so that the content of the entry it looks for stays in Valkey.
    private const string HighestLag = """
        local unread = redis.call('XRANGE', KEYS[1], ARGV[1], '+', 'COUNT', 1)
        return #unread > 0 and redis.call('XLEN', KEYS[1]) or 0
        """;

    private static readonly TimeSpan _maxRetryDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _deadLetterRetention = TimeSpan.FromDays(30);
    private static readonly TimeSpan _errorDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan _measureInterval = TimeSpan.FromSeconds(10);
    private readonly string _consumer = Guid.CreateVersion7(time.GetUtcNow()).ToString();
    private readonly TimeSpan _retryBase = TimeSpan.FromMilliseconds(options.RetryBaseMilliseconds);
    private readonly TimeSpan _handlerTimeout = TimeSpan.FromSeconds(options.HandlerTimeoutSeconds);
    private DateTimeOffset _nextMeasurement;

    /// <summary>The streams that this consumer reads and trims.</summary>
    public IReadOnlyList<string> Streams => definition.Streams;

    private string DeadLetters => $"events:dlq:{definition.Name}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The host starts its services one after the other, and Connect waits for the connection.
        await Task.Yield();
        await using var connection = connections.Connect(configuration =>
        {
            configuration.ClientName = $"consumer-{definition.Name}";
            configuration.AsyncTimeout = 10_000;
            configuration.Protocol = RedisProtocol.Resp2; // Fixes the shape of the replies parsed below.
        });
        var database = connection.GetDatabase();
        var isReady = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!isReady)
                {
                    // While the database is away nothing is read or claimed, because that would use up attempts.
                    await processed.CheckAsync(stoppingToken);
                    await CreateGroupsAsync(database);
                    isReady = true;
                }

                await RetryPendingAsync(database, stoppingToken);
                await HandleNewAsync(database, stoppingToken);

                await MeasureAsync(database);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The boundary of a consumer loop (CG-27). What was not acknowledged stays pending.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                // Among others NOGROUP: Valkey lost the group or the whole stream (FM-23); or the database is away.
                isReady = false;
                LogInterrupted(logger, definition.Name, exception);
                await Task.Delay(_errorDelay, time, stoppingToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task CreateGroupsAsync(IDatabase database)
    {
        foreach (var stream in definition.Streams)
        {
            // From the beginning of the stream: after a loss the entries that are there have not been handled, or are
            // recognised as processed.
            await database.EnsureConsumerGroupAsync(stream, definition.Name);
        }
    }

    private async Task HandleNewAsync(IDatabase database, CancellationToken cancellationToken)
    {
        var entries = await ReadNewAsync(database, cancellationToken);
        var refreshedAt = time.GetTimestamp();
        for (var index = 0; index < entries.Count; index++)
        {
            // The entries wait in this process while the ones before them are handled. Without a sign of life another
            // process would take them for abandoned.
            if (time.GetElapsedTime(refreshedAt) > _handlerTimeout / 2)
            {
                foreach (var waiting in entries.Skip(index).GroupBy(entry => entry.Stream))
                {
                    await database.StreamClaimIdsOnlyAsync(
                        waiting.Key, definition.Name, _consumer, 0, [.. waiting.Select(entry => entry.Entry.Id)]);
                }

                refreshedAt = time.GetTimestamp();
            }

            await HandleAsync(database, entries[index].Stream, entries[index].Entry, attempt: 1, cancellationToken);
        }
    }

    private async Task<List<(string Stream, StreamEntry Entry)>> ReadNewAsync(
        IDatabase database, CancellationToken cancellationToken)
    {
        // Short pauses between retries need a short block, because the same loop does both.
        var block = Math.Min(MaxBlockMilliseconds, options.RetryBaseMilliseconds);
        object[] arguments =
        [
            "GROUP", definition.Name, _consumer, "COUNT", BatchSize, "BLOCK", block, "STREAMS",
            .. definition.Streams.Select(stream => (RedisKey)stream), .. definition.Streams.Select(_ => ">"),
        ];
        var reply = await database.ExecuteAsync("XREADGROUP", arguments).WaitAsync(cancellationToken);
        var entries = new List<(string, StreamEntry)>();
        if (!reply.IsNull)
        {
            foreach (var stream in (RedisResult[])reply!)
            {
                foreach (var entry in (RedisResult[])stream[1]!)
                {
                    var values = (RedisValue[])entry[1]!;
                    entries.Add(((string)stream[0]!, new StreamEntry(
                        (RedisValue)entry[0],
                        [.. values.Chunk(2).Select(pair => new NameValueEntry(pair[0], pair[1]))])));
                }
            }
        }

        return entries;
    }

    private async Task RetryPendingAsync(IDatabase database, CancellationToken cancellationToken)
    {
        foreach (var stream in definition.Streams)
        {
            // All pages: the oldest entries may be the ones that keep failing.
            RedisValue start = "-";
            while (true)
            {
                var page = await database.StreamPendingMessagesAsync(
                    stream, definition.Name, BatchSize, RedisValue.Null, start, "+", options.RetryBaseMilliseconds);
                foreach (var item in page)
                {
                    await RetryAsync(database, stream, item, cancellationToken);
                }

                if (page.Length < BatchSize)
                {
                    break;
                }

                start = "(" + page[^1].MessageId;
            }
        }
    }

    private async Task RetryAsync(
        IDatabase database, string stream, StreamPendingMessageInfo item, CancellationToken cancellationToken)
    {
        // This loop handles one entry at a time, so an own pending entry has failed. One of another process may still be
        // in work or waiting there: HandleNewAsync gives a sign of life at the latest after 1.5 handler timeouts.
        var delay = RetryDelay(item.DeliveryCount);
        if (item.ConsumerName != _consumer && delay < _handlerTimeout * 2)
        {
            delay = _handlerTimeout * 2;
        }

        if (item.IdleTimeInMilliseconds < delay.TotalMilliseconds)
        {
            return;
        }

        // Of several processes only one gets the entry: claiming resets the idle time.
        var claimed = await database.StreamClaimAsync(
            stream, definition.Name, _consumer, (long)delay.TotalMilliseconds, [item.MessageId]);
        foreach (var entry in claimed.Where(entry => !entry.IsNull))
        {
            await HandleAsync(database, stream, entry, item.DeliveryCount + 1, cancellationToken);
        }
    }

    private TimeSpan RetryDelay(int attempts)
    {
        var delay = _retryBase * Math.Pow(2, Math.Min(attempts, 30) - 1);
        return delay < _maxRetryDelay ? delay : _maxRetryDelay;
    }

    private async Task HandleAsync(
        IDatabase database, string stream, StreamEntry entry, int attempt, CancellationToken cancellationToken)
    {
        var body = entry[ValkeyEventBus.Field];
        Guid? eventId = null;
        if (attempt > MaxAttempts)
        {
            // The last attempt never reported a result: probably this event ends the process.
            await MoveToDeadLettersAsync(database, stream, entry.Id, body, attempt - 1, "Interrupted");
            return;
        }

        try
        {
            var received = JsonSerializer.Deserialize<CloudEvent<JsonElement>>(((ReadOnlyMemory<byte>)body).Span, WireJson.Options)
                ?? throw new JsonException("The entry has no event.");
            eventId = received.Id;
            if (definition.Handlers.TryGetValue(received.Type, out var handler)
                && !await processed.ContainsAsync(definition.Name, received.Id, cancellationToken))
            {
                await InvokeAsync(handler, received, cancellationToken);
                await processed.AddAsync(definition.Name, received.Id, cancellationToken);
            }
        }
#pragma warning disable CA1031 // The boundary of a consumer (CG-27): any failure is retried, then moved to the DLQ.
        catch (Exception exception) when (
            exception is not ProcessedEventsUnavailableException && !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            metrics.CountError(definition.Name);
            // Never the exception itself: its message could repeat the content of the event (NFR-030).
            LogHandlerFailed(logger, definition.Name, eventId, attempt, exception.GetType().Name, exception.StackTrace);
            if (attempt == MaxAttempts)
            {
                await MoveToDeadLettersAsync(database, stream, entry.Id, body, attempt, exception.GetType().Name);
            }

            return;
        }

        await database.StreamAcknowledgeAsync(stream, definition.Name, entry.Id);
    }

    private async Task InvokeAsync(
        EventHandler handler, CloudEvent<JsonElement> received, CancellationToken cancellationToken)
    {
        ActivityContext.TryParse(received.TraceParent, null, isRemote: true, out var parent);
        using var activity = ConsumerMetrics.Activities.StartActivity(
            $"consume {definition.Name}", ActivityKind.Consumer, parent);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_handlerTimeout);
        await handler(received, deadline.Token);
    }

    /// <summary>First the copy, then the acknowledgement: a crash in between leaves a duplicate, not a gap.</summary>
    private async Task MoveToDeadLettersAsync(
        IDatabase database, string stream, RedisValue id, RedisValue body, int attempts, string error)
    {
        var oldest = (time.GetUtcNow() - _deadLetterRetention).ToUnixTimeMilliseconds();
        await database.ExecuteAsync(
            "XADD", (RedisKey)DeadLetters, "MINID", "~", oldest, "*",
            ValkeyEventBus.Field, body, "stream", stream, "entry_id", id,
            "attempts", attempts.ToString(CultureInfo.InvariantCulture), "error", error);
        await database.StreamAcknowledgeAsync(stream, definition.Name, id);
        LogDeadLetter(logger, definition.Name, attempts);
    }

    private async Task MeasureAsync(IDatabase database)
    {
        if (time.GetUtcNow() < _nextMeasurement)
        {
            return;
        }

        _nextMeasurement = time.GetUtcNow() + _measureInterval;
        // Here and not only when something is added: message content must not stay longer than promised on a quiet stream
        // (data-model §4).
        await database.ExecuteAsync(
            "XTRIM", (RedisKey)DeadLetters, "MINID", (time.GetUtcNow() - _deadLetterRetention).ToUnixTimeMilliseconds());
        long lag = 0;
        foreach (var stream in definition.Streams)
        {
            await trimmer.TrimAsync(database, stream);
            var group = (await database.StreamGroupInfoAsync(stream)).FirstOrDefault(info => info.Name == definition.Name);
            lag += (group.Lag ?? await FindHighestLagAsync(database, stream, group.LastDeliveredId)) + group.PendingMessageCount;
        }

        metrics.SetState(definition.Name, lag, await database.StreamLengthAsync(DeadLetters));
    }

    /// <summary>
    /// Valkey does not know the lag while an entry after the last delivered one was deleted, as the relay does with a batch
    /// that did not fit. Then this is the length of the stream, which is too high but never hides that events wait; or 0
    /// when nothing is left to read, which Valkey does not see if the newest entries were deleted.
    /// </summary>
    private static async Task<long> FindHighestLagAsync(IDatabase database, string stream, string? lastDelivered) =>
        (long)await database.ScriptEvaluateAsync(HighestLag, [stream], [$"({lastDelivered ?? "0-0"}"]);

    [LoggerMessage(LogLevel.Warning, "Consumer {Consumer} was interrupted; continuing")]
    private static partial void LogInterrupted(ILogger logger, string consumer, Exception exception);

    [LoggerMessage(
        LogLevel.Warning, "Consumer {Consumer} failed on event {EventId}, attempt {Attempt}: {ErrorType}\n{StackTrace}")]
    private static partial void LogHandlerFailed(
        ILogger logger, string consumer, Guid? eventId, int attempt, string errorType, string? stackTrace);

    [LoggerMessage(LogLevel.Error, "Consumer {Consumer} moved an event to its dead-letter stream after {Attempt} attempts")]
    private static partial void LogDeadLetter(ILogger logger, string consumer, int attempt);
}
