using System.Net.WebSockets;
using ChatCore.Identity.Contracts;
using ChatCore.Platform.Identity;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Logging;

namespace ChatCore.Realtime.Application;

/// <summary>Runs one connection from the ticket to the close frame (realtime-protocol §2, §5, §8).</summary>
internal sealed partial class ConnectionHandler(
    IRealtimeTickets tickets,
    IConnectionRegistry registry,
    LocalConnections connections,
    SessionGuard sessions,
    RealtimeMetrics metrics,
    GatewayOptions options,
    TimeProvider time,
    ILogger<ConnectionHandler> logger)
{
    private const int MaxClientFrameBytes = 4096;

    public async Task RunAsync(WebSocket socket, string ticket, CancellationToken cancellationToken)
    {
        // The handshake is complete even when the ticket is wrong: a browser can read a close code, but not the HTTP
        // status of a failed upgrade.
        var (identity, refusal) = await UseTicketAsync(ticket, cancellationToken);
        using var connection = new ClientConnection(
            socket,
            identity ?? new ConnectionIdentity(
                Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, DateTimeOffset.MaxValue),
            UuidV7.Create(time),
            options.SendQueueFrames,
            time);
        connections.Track(connection);
        var writing = connection.WriteAsync();
        refusal ??= await FindRefusalAsync(connection, cancellationToken);
        if (refusal is { } code)
        {
            metrics.CountConnect(code switch
            {
                CloseCode.InvalidTicket => "invalid_ticket",
                CloseCode.SessionEnded => "session_ended",
                _ => "unavailable",
            });
            connection.Close(code);
        }

        try
        {
            await ReadFramesAsync(connection);
        }
#pragma warning disable CA1031 // The boundary of a connection (CG-27): the client gets a close code it can act on.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(logger, connection.Id, exception);
            connection.Close(CloseCode.InternalError);
        }

        await writing;
        connections.Untrack(connection);
        if (connections.Remove(connection))
        {
            await IgnoreValkeyErrorsAsync(
                () => registry.RemoveAsync(connection.Identity.UserId, connection.Identity.DeviceId, connection.Id),
                connection);
        }

        metrics.CountClose(connection.ClosedWith ?? CloseCode.Normal);
    }

    private async Task<(ConnectionIdentity? Identity, CloseCode? Refusal)> UseTicketAsync(
        string ticket, CancellationToken cancellationToken)
    {
        try
        {
            var identity = await tickets.ConsumeAsync(ticket, cancellationToken);
            return (identity, identity is null ? CloseCode.InvalidTicket : null);
        }
#pragma warning disable CA1031 // The boundary of a connection (CG-27).
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            // Not 4001, after which the client would try again at once: Valkey is away.
            LogNotAdmitted(logger, exception);
            return (null, CloseCode.InternalError);
        }
    }

    /// <summary>
    /// After the connection is tracked and before the first frame is read. Without an answer the connection is refused,
    /// because nobody would close it when its session has ended.
    /// </summary>
    private async Task<CloseCode?> FindRefusalAsync(ClientConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            return await sessions.AdmitAsync(connection.Identity.SessionId, cancellationToken)
                ? null
                : CloseCode.SessionEnded;
        }
#pragma warning disable CA1031 // The boundary of a connection (CG-27).
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogNotAdmitted(logger, exception);
            return CloseCode.InternalError;
        }
    }

    private async Task ReadFramesAsync(ClientConnection connection)
    {
        // One byte more than allowed, so that a frame of exactly the maximum size is not taken for a longer one.
        var buffer = new byte[MaxClientFrameBytes + 1];
        var isOpen = false;
        connection.SetDeadline(TimeSpan.FromSeconds(options.HelloTimeoutSeconds), CloseCode.ProtocolViolation);
        while (await connection.ReadAsync(buffer) is { } text)
        {
            if (!Frames.TryRead(text, out var frame))
            {
                connection.Close(CloseCode.ProtocolViolation);
                continue;
            }

            if (isOpen)
            {
                connection.SetDeadline(TimeSpan.FromSeconds(options.IdleTimeoutSeconds), CloseCode.GoingAway);
            }

            switch (frame)
            {
                case null:
                    SendError(connection, "invalid_frame", answerTo: null);
                    break;
                case { Type: "hello" } when !isOpen:
                    isOpen = await OpenAsync(connection, frame);
                    break;
                case not null when !isOpen:
                    SendError(connection, "hello_required", frame.Id);
                    break;
                case { Type: "ping" }:
                    connection.TrySend(Frames.Write("pong", new { ServerTime = Now() }, time, frame.Id));
                    await IgnoreValkeyErrorsAsync(() => RefreshRouteAsync(connection), connection);
                    break;
                default:
                    break; // Unknown frames are ignored (ADR-0016).
            }
        }
    }

    private async Task<bool> OpenAsync(ClientConnection connection, ClientFrame hello)
    {
        var epoch = await registry.GetDataEpochAsync();
        if (epoch is null)
        {
            // Without it the client cannot know whether its local data is still valid; it reconnects with backoff.
            connection.Close(CloseCode.InternalError);
            return false;
        }

        // First reachable, then hello_ok: every message stored after hello_ok arrives here, and the client fetches the
        // earlier ones when it syncs.
        connections.Add(connection);
        await registry.RegisterAsync(connection.Identity.UserId, connection.Identity.DeviceId, connection.Id);
        connection.SetDeadline(TimeSpan.FromSeconds(options.IdleTimeoutSeconds), CloseCode.GoingAway);
        connection.TrySend(Frames.Write(
            "hello_ok",
            new
            {
                ConnectionId = connection.Id,
                connection.Identity.SessionId,
                ServerTime = Now(),
                Capabilities = Array.Empty<string>(),
                HeartbeatIntervalMs = options.HeartbeatSeconds * 1000,
                IdleTimeoutMs = options.IdleTimeoutSeconds * 1000,
                MaxClientFrameBytes,
                DataEpoch = epoch.Value,
            },
            time,
            hello.Id));
        metrics.CountConnect("ok");
        return true;
    }

    private async Task RefreshRouteAsync(ClientConnection connection)
    {
        if (!await registry.RefreshAsync(connection.Identity.UserId, connection.Identity.DeviceId, connection.Id))
        {
            // The device is connected to another gateway now, which receives its messages.
            connection.Close(CloseCode.Replaced);
        }
    }

    private void SendError(ClientConnection connection, string code, Guid? answerTo) =>
        connection.TrySend(Frames.Write("error", new { Code = code, Retryable = false }, time, answerTo));

    private DateTime Now() => time.GetUtcNow().UtcDateTime;

    /// <summary>The route expires by itself, and the next ping tries again.</summary>
    private async Task IgnoreValkeyErrorsAsync(Func<Task> operation, ClientConnection connection)
    {
        try
        {
            await operation();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogRouteFailed(logger, connection.Id, exception);
        }
    }

    [LoggerMessage(LogLevel.Warning, "A connection was refused, because its ticket or session could not be checked")]
    private static partial void LogNotAdmitted(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Error, "Connection {ConnectionId} failed")]
    private static partial void LogFailed(ILogger logger, Guid connectionId, Exception exception);

    [LoggerMessage(LogLevel.Warning, "The route of connection {ConnectionId} could not be updated")]
    private static partial void LogRouteFailed(ILogger logger, Guid connectionId, Exception exception);
}
