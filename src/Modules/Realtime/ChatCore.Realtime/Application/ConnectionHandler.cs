using System.Collections.Frozen;
using System.Net.WebSockets;
using System.Text.Json.Serialization;
using ChatCore.Identity.Contracts;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Realtime;
using ChatCore.Presence.Contracts;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Logging;

namespace ChatCore.Realtime.Application;

/// <summary>Runs one connection from the ticket to the close frame (realtime-protocol §2, §5, §8).</summary>
internal sealed partial class ConnectionHandler(
    IRealtimeTickets tickets,
    IConnectionRegistry registry,
    LocalConnections connections,
    SessionGuard sessions,
    IEnumerable<GatewayCapability> capabilities,
    IReceiptCommands receipts,
    IPresenceConnections presence,
    IPresenceViewers viewers,
    IPageActivity activity,
    RealtimeMetrics metrics,
    GatewayOptions options,
    TimeProvider time,
    ILogger<ConnectionHandler> logger)
{
    private const int MaxClientFrameBytes = 4096;

    // Of all frames, not only of pings: a browser slows down the timer of a tab in the background.
    private static readonly TimeSpan _pauseBetweenSigns = TimeSpan.FromSeconds(10);
    private readonly FrozenSet<string> _capabilities = capabilities.Select(offered => offered.Name).ToFrozenSet();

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
            options,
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

        // Before the last frames are sent, which can take a moment.
        presence.Closed(connection.Identity.UserId, connection.Id);
        viewers.Leave(connection.Id);
        await writing;
        connections.Untrack(connection);
        if (connections.Remove(connection))
        {
            await IgnoreValkeyErrorsAsync(
                () => registry.RemoveAsync(connection.Identity.UserId, connection.Identity.DeviceId, connection.Id),
                connection);
        }

        var closedWith = connection.ClosedWith ?? CloseCode.Normal;
        metrics.CountClose(closedWith);
        if (closedWith is CloseCode.SlowConsumer)
        {
            LogSlowConsumer(logger, connection.Id, connection.Identity.UserId);
        }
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
        var isVisible = false; // Until the client says so: one notification too many is better than one that never comes.
        var seenAt = time.GetTimestamp();
        var limiter = new FrameLimiter(time);
        connection.SetDeadline(TimeSpan.FromSeconds(options.HelloTimeoutSeconds), CloseCode.ProtocolViolation);
        while (await connection.ReadAsync(buffer) is { } text)
        {
            // Any frame shows that the client is there, also one that is refused. Before hello it does not extend the time.
            if (isOpen)
            {
                connection.SetDeadline(TimeSpan.FromSeconds(options.IdleTimeoutSeconds), CloseCode.GoingAway);
                if (time.GetElapsedTime(seenAt) >= _pauseBetweenSigns)
                {
                    seenAt = time.GetTimestamp();
                    presence.Seen(connection.Identity.UserId, connection.Id);
                }
            }

            // Before the text is parsed, so that a flood costs as little as possible.
            var decision = limiter.Count();
            if (decision is not FrameDecision.Allowed)
            {
                Refuse(connection, decision);
                continue;
            }

            if (!Frames.TryRead(text, out var frame))
            {
                connection.Close(CloseCode.ProtocolViolation);
                continue;
            }

            switch (frame)
            {
                case null:
                    SendError(connection, "invalid_frame", answerTo: null);
                    break;
                case { Type: "hello" } when isOpen || frame.Hello is null:
                    SendError(connection, "invalid_frame", frame.Id); // Once, and as in the contract.
                    break;
                case { Type: "hello" }:
                    isOpen = await OpenAsync(connection, frame);
                    break;
                case not null when !isOpen:
                    SendError(connection, "hello_required", frame.Id);
                    break;
                case { Type: "ping" }:
                    connection.TrySend(Frames.Write("pong", new { ServerTime = Now() }, time, frame.Id));
                    await IgnoreValkeyErrorsAsync(() => RefreshRouteAsync(connection), connection);
                    // The client reports only changes, but the page is in front of somebody all the time. Not when the
                    // device has another connection by now, which speaks for it.
                    if (isVisible && connection.ClosedWith is null)
                    {
                        activity.Visible(connection.Identity.UserId, connection.Identity.DeviceId);
                    }

                    break;
                case { Type: ActivityReport.Type, IsVisible: null }:
                    SendError(connection, "invalid_frame", frame.Id);
                    break;
                case { IsVisible: { } isVisibleNow }:
                    if (isVisible || isVisibleNow)
                    {
                        activity.Visible(connection.Identity.UserId, connection.Identity.DeviceId); // Also until now.
                    }

                    isVisible = isVisibleNow;
                    break;
                case { Type: ReceiptReport.DeliveredType or ReceiptReport.ReadType }
                    when !_capabilities.Contains(GatewayCapability.Receipts):
                    break; // Switched off. The client reports again at the next read.
                case { Type: ReceiptReport.DeliveredType or ReceiptReport.ReadType, Receipts: null }:
                    SendError(connection, "invalid_frame", frame.Id);
                    break;
                case { Receipts: { } reports }:
                    await ForwardAsync(connection, reports);
                    break;
                case { Type: PresenceList.SubscribeType }
                    when !connection.Capabilities.Contains(GatewayCapability.Presence):
                    // The client waits for an answer, unlike after typing, which is ignored (realtime-protocol §4).
                    SendError(connection, "capability_not_negotiated", frame.Id);
                    break;
                case { Type: PresenceList.SubscribeType, People: null }:
                    SendError(connection, "invalid_frame", frame.Id);
                    break;
                case { People: { } people }:
                    Watch(connection, people, frame.Id);
                    break;
                default:
                    break; // Unknown frames are ignored (ADR-0016), and so are those of later stories.
            }
        }
    }

    /// <summary>
    /// Hands reports to the worker, which checks the rights and stores them (ADR-0010). Waiting for the answer keeps the
    /// frames of a connection in their order and lets a slow Valkey slow this client down, not the memory grow.
    /// </summary>
    private async Task ForwardAsync(ClientConnection connection, IReadOnlyList<ReceiptReport> reports)
    {
        var (user, device, now) = (connection.Identity.UserId, connection.Identity.DeviceId, time.GetUtcNow());
        if (!await receipts.TryAddAsync(
            [.. reports.Select(report => new ReceiptCommand(
                user, device, report.ConversationId, report.DeliveredSeq, report.ReadSeq, now))],
            CancellationToken.None))
        {
            // Valkey is away. The pointers advance with the next report, and after the interruption the client syncs.
            LogReceiptsLost(logger, connection.Id);
        }
    }

    private void Watch(ClientConnection connection, IReadOnlyList<Guid> people, Guid frameId)
    {
        if (people.Count > IPresenceViewers.MaxPeople)
        {
            SendError(connection, "payload_too_large", frameId);
        }

        viewers.Watch(
            connection.Identity.UserId,
            connection.Id,
            [.. people.Take(IPresenceViewers.MaxPeople)],
            status => connection.TrySend(
                Frames.Write(
                    "presence",
                    new { status.UserId, status.Status, LastSeenAt = status.LastSeenAt?.UtcDateTime },
                    time),
                isTransient: true));
    }

    private void Refuse(ClientConnection connection, FrameDecision decision)
    {
        metrics.CountRefusedFrame();
        if (decision is FrameDecision.Abusive)
        {
            connection.Close(CloseCode.RateLimited);
        }
        else if (decision is FrameDecision.Refused)
        {
            // Without a reference: the frame was not read.
            SendError(connection, "rate_limited", answerTo: null, FrameLimiter.RetryAfter);
        }
    }

    private async Task<bool> OpenAsync(ClientConnection connection, ClientFrame hello)
    {
        var (_, version, offered) = hello.Hello!;
        if (!options.Supports(version))
        {
            metrics.CountConnect("unsupported_version");
            connection.Close(CloseCode.UnsupportedVersion);
            return false;
        }

        var epoch = await registry.GetDataEpochAsync();
        if (epoch is null)
        {
            // Without it the client cannot know whether its local data is still valid; it reconnects with backoff.
            connection.Close(CloseCode.InternalError);
            return false;
        }

        // First reachable, then hello_ok: every message stored after hello_ok arrives here, and the client fetches the
        // earlier ones when it syncs.
        connection.Capabilities = offered.Where(_capabilities.Contains).ToFrozenSet();
        connections.Add(connection);
        await registry.RegisterAsync(connection.Identity.UserId, connection.Identity.DeviceId, connection.Id);
        connection.SetDeadline(TimeSpan.FromSeconds(options.IdleTimeoutSeconds), CloseCode.GoingAway);
        connection.TrySend(Frames.Write(
            "hello_ok",
            new HelloOk(
                connection.Id,
                connection.Identity.SessionId,
                Now(),
                connection.Capabilities,
                options.HeartbeatSeconds * 1000,
                options.IdleTimeoutSeconds * 1000,
                MaxClientFrameBytes,
                options.MinClientVersion is { Length: > 0 } minimum ? minimum : null,
                epoch.Value),
            time,
            hello.Id));
        presence.Seen(connection.Identity.UserId, connection.Id);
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

    private void SendError(ClientConnection connection, string code, Guid? answerTo, TimeSpan? retryAfter = null) =>
        connection.TrySend(Frames.Write(
            "error",
            new Error(code, retryAfter is not null, (int?)retryAfter?.TotalMilliseconds),
            time,
            answerTo));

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

    /// <summary>HelloOkData in ws-frames.schema.json.</summary>
    private sealed record HelloOk(
        Guid ConnectionId,
        Guid SessionId,
        DateTime ServerTime,
        IReadOnlyCollection<string> Capabilities,
        int HeartbeatIntervalMs,
        int IdleTimeoutMs,
        int MaxClientFrameBytes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MinClientVersion,
        int DataEpoch);

    /// <summary>ErrorData in ws-frames.schema.json.</summary>
    private sealed record Error(
        string Code,
        bool Retryable,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetryAfterMs);

    [LoggerMessage(LogLevel.Warning, "A connection was refused, because its ticket or session could not be checked")]
    private static partial void LogNotAdmitted(ILogger logger, Exception exception);

    // Tells one client from many (RB-04); a metric may not have the user as a label.
    [LoggerMessage(LogLevel.Information, "Connection {ConnectionId} of user {UserId} was closed, because it read too slowly")]
    private static partial void LogSlowConsumer(ILogger logger, Guid connectionId, Guid userId);

    [LoggerMessage(LogLevel.Error, "Connection {ConnectionId} failed")]
    private static partial void LogFailed(ILogger logger, Guid connectionId, Exception exception);

    [LoggerMessage(LogLevel.Warning, "Receipts of connection {ConnectionId} could not be handed to the worker")]
    private static partial void LogReceiptsLost(ILogger logger, Guid connectionId);

    [LoggerMessage(LogLevel.Warning, "The route of connection {ConnectionId} could not be updated")]
    private static partial void LogRouteFailed(ILogger logger, Guid connectionId, Exception exception);
}
