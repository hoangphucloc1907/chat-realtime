using System.Globalization;
using System.Runtime.CompilerServices;
using ChatCore.Platform.Data;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application;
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
    RealtimeMetrics metrics,
    TimeProvider time,
    ILogger<ValkeyGatewayInbox> logger) : IGatewayInbox
{
    private const int BatchSize = 100;

    // Shorter than the timeout of the client, so that a quiet stream is not taken for a dead connection.
    private const int BlockMilliseconds = 2_000;
    private const int CommandTimeoutMilliseconds = 10_000;
    private static readonly TimeSpan _retry = TimeSpan.FromMilliseconds(500);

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
        var lastId = "0-0";
        var isInterrupted = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            RedisResult reply;
            try
            {
                reply = await connection.GetDatabase()
                    .ExecuteAsync(
                        "XREAD", "COUNT", BatchSize,
                        // After an interruption the first answer tells that Valkey is back, so it must not wait.
                        "BLOCK", isInterrupted ? 1 : BlockMilliseconds,
                        "STREAMS", GatewayKeys.Stream(gateway.Id), lastId)
                    .WaitAsync(cancellationToken);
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
                yield return new InterruptedEntry();
            }

            var entries = Parse(reply).ToList();
            metrics.SetStreamLag(entries is [var oldest, ..] ? time.GetUtcNow() - TimeOf(oldest.Id) : TimeSpan.Zero);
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
                : null);
    }

    [LoggerMessage(LogLevel.Warning, "The gateway stream could not be read; continuing from the last entry")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
