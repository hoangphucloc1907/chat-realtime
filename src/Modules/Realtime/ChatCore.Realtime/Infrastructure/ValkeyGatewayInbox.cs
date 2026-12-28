using System.Globalization;
using System.Runtime.CompilerServices;
using ChatCore.Platform.Data;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ChatCore.Realtime.Infrastructure;

/// <summary>
/// Reads the stream of this gateway with XREAD BLOCK. StackExchange.Redis sends all commands of a multiplexer over one
/// connection and has no blocking commands for that reason: a blocked read would hold up everything behind it. This
/// class therefore has a connection of its own, on which it sends nothing but this one command.
/// </summary>
internal sealed partial class ValkeyGatewayInbox(
    ValkeyConnections connections,
    GatewayIdentity gateway,
    IStreamLag streamLag,
    TimeProvider time,
    ILogger<ValkeyGatewayInbox> logger) : IGatewayInbox
{
    private const string NothingRead = "0-0";
    private const int BatchSize = 100;

    // Shorter than the timeout of the client, so that a quiet stream is not taken for a dead connection.
    private const int BlockMilliseconds = 2_000;
    private const int CommandTimeoutMilliseconds = 10_000;
    private static readonly TimeSpan _retry = TimeSpan.FromMilliseconds(500);

    // A gateway that keeps up is far below it. What is cut off is at least MaxStreamLength entries old.
    private static readonly TimeSpan _behind = TimeSpan.FromSeconds(1);

    public async IAsyncEnumerable<InboxEntry> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var connection = connections.Connect(options =>
        {
            options.ClientName = "gateway-inbox";
            options.AsyncTimeout = CommandTimeoutMilliseconds;
            // RESP2 fixes the shape of the reply that Parse expects.
            options.Protocol = RedisProtocol.Resp2;
        });
        // The ID of the gateway is new, so its stream starts empty: from the beginning means nothing is missed.
        var lastId = NothingRead;
        var isInterrupted = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            List<(string Id, InboxEntry? Entry)> entries;
            TimeSpan lag;
            bool isTrimmed;
            try
            {
                var reply = await connection.GetDatabase()
                    .ExecuteAsync(
                        "XREAD", "COUNT", BatchSize,
                        // After an interruption the first answer tells that Valkey is back, so it must not wait.
                        "BLOCK", isInterrupted ? 1 : BlockMilliseconds,
                        "STREAMS", GatewayKeys.Stream(gateway.Id), lastId)
                    .WaitAsync(cancellationToken);
                entries = [.. Parse(reply)];
                lag = entries is [var oldest, ..] ? time.GetUtcNow() - TimeOf(oldest.Id) : TimeSpan.Zero;
                // Only somebody who is behind can miss entries, so nobody else pays for the question.
                isTrimmed = !isInterrupted
                    && (entries.Count == BatchSize || lag > _behind)
                    && await IsTrimmedAsync(connection.GetDatabase(), lastId).WaitAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                LogFailed(logger, exception);
                isInterrupted = true;
                await Task.Delay(_retry, time, cancellationToken);
                continue;
            }

            if (isInterrupted)
            {
                isInterrupted = false;
                yield return new InterruptedEntry(InterruptedEntry.BrokerReconnected);
            }
            else if (isTrimmed)
            {
                yield return new InterruptedEntry(InterruptedEntry.StreamTrimmed);
            }

            streamLag.Set(lag);
            foreach (var (id, entry) in entries)
            {
                lastId = id;
                if (entry is not null)
                {
                    yield return entry;
                }
            }
        }
    }

    /// <summary>
    /// Whether entries after <paramref name="lastId"/> were cut off before this gateway has read them. The stream is cut only
    /// at its beginning, so as long as the last entry that was read is still there, nothing after it is missing.
    /// </summary>
    /// <remarks>
    /// Asked after the reading: a cut in between counts as well. If exactly the entries up to the last one were cut, nothing
    /// is missing, and the clients sync for nothing.
    /// </remarks>
    private async Task<bool> IsTrimmedAsync(IDatabase database, string lastId)
    {
        var reply = await database.ExecuteAsync("XINFO", "STREAM", (RedisKey)GatewayKeys.Stream(gateway.Id));
        var items = (RedisResult[])reply!;
        var fields = items.Chunk(2).ToDictionary(pair => pair[0].ToString(), pair => pair[1]);
        if (lastId == NothingRead)
        {
            return (long)fields["entries-added"] > (long)fields["length"];
        }

        return fields["first-entry"] is { IsNull: false } first && IsAfter(first[0].ToString(), lastId);
    }

    private static bool IsAfter(string id, string other)
    {
        var (left, right) = (Split(id), Split(other));
        return left.Time != right.Time ? left.Time > right.Time : left.Number > right.Number;

        static (ulong Time, ulong Number) Split(string id)
        {
            var separator = id.IndexOf('-');
            return (
                ulong.Parse(id.AsSpan(0, separator), CultureInfo.InvariantCulture),
                ulong.Parse(id.AsSpan(separator + 1), CultureInfo.InvariantCulture));
        }
    }

    // Valkey begins every ID with its clock: milliseconds-number.
    private static DateTimeOffset TimeOf(string id) => DateTimeOffset.FromUnixTimeMilliseconds(
        long.Parse(id.AsSpan(0, id.IndexOf('-')), CultureInfo.InvariantCulture));

    // [[stream, [[id, [field, value, ...]], ...]]], or null when the time ran out.
    private static IEnumerable<(string Id, InboxEntry? Entry)> Parse(RedisResult reply)
    {
        if (reply.IsNull)
        {
            yield break;
        }

        foreach (var item in (RedisResult[])reply[0][1]!)
        {
            var values = (RedisValue[])item[1]!;
            var fields = new Dictionary<string, RedisValue>();
            for (var index = 0; index + 1 < values.Length; index += 2)
            {
                fields[values[index].ToString()] = values[index + 1];
            }

            yield return (item[0].ToString(), ToEntry(fields));
        }
    }

    // An entry of an unknown form comes from a newer version and is skipped (ADR-0016).
    private static InboxEntry? ToEntry(Dictionary<string, RedisValue> fields)
    {
        var traceParent = fields.TryGetValue(GatewayKeys.TraceParentField, out var trace) ? trace.ToString() : null;
        if (fields.TryGetValue(GatewayKeys.ControlField, out var control))
        {
            return control == GatewayKeys.CloseSession
                && fields.TryGetValue(GatewayKeys.SessionField, out var field)
                && Guid.TryParse(field.ToString(), out var session)
                    ? new CloseSessionEntry(session, traceParent)
                    : null;
        }

        if (!fields.TryGetValue(GatewayKeys.TargetsField, out var targets)
            || !fields.TryGetValue(GatewayKeys.PayloadField, out var payload))
        {
            return null;
        }

        var devices = new List<Guid>();
        foreach (var target in targets.ToString().Split(','))
        {
            if (Guid.TryParse(target, out var device))
            {
                devices.Add(device);
            }
        }

        return new DeliveryEntry(
            devices,
            (ReadOnlyMemory<byte>)payload,
            traceParent,
            fields.TryGetValue(GatewayKeys.ReceivedAtField, out var received)
                && long.TryParse(received.ToString(), CultureInfo.InvariantCulture, out var milliseconds)
                ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
                : null,
            fields.TryGetValue(GatewayKeys.CapabilityField, out var capability) ? capability.ToString() : null);
    }

    [LoggerMessage(LogLevel.Warning, "The gateway stream could not be read; continuing from the last entry")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
