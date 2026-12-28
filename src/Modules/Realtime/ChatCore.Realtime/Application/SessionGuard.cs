using ChatCore.Identity.Contracts;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Realtime.Application;

/// <summary>
/// Sees to it that no connection outlives its session (ADR-0013 §5, §7, flow F16). A session can end at any moment, also
/// while its connection is being opened. Both sides write first and read afterwards, on the same Valkey:
/// <list type="bullet">
/// <item>the gateway notes that it has the session, then looks whether the session has ended;</item>
/// <item>the worker (<see cref="RealtimeControl"/>) notes that the session has ended, then looks who has it.</item>
/// </list>
/// Whoever is second sees what the first has written, so at least one of them closes the connection. The gateway repeats
/// its side, because the notes expire and Valkey can lose them.
/// <para>
/// For the same reason it repairs everything else this gateway has in Valkey after an interruption, and only then tells the
/// clients to sync: a message that is sent right after their sync must find its way here.
/// </para>
/// </summary>
internal sealed partial class SessionGuard(
    IConnectionRegistry registry,
    IEndedSessions ended,
    LocalConnections connections,
    RealtimeMetrics metrics,
    TimeProvider time,
    ILogger<SessionGuard> logger) : BackgroundService
{
    private const int BatchSize = 200;

    // Several times within the lifetime of the note, which is 120 s.
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan _retry = TimeSpan.FromSeconds(1);

    // Shorter than auth:revoked is kept (16 minutes). After a longer time without a look, a session can have ended without
    // a trace that is still there.
    private static readonly TimeSpan _longestGap = TimeSpan.FromMinutes(10);
    private long _lastCheck = time.GetTimestamp();
    private TaskCompletionSource _asked = NewSignal();
    private string? _interruption;

    /// <summary>
    /// False when the session has ended. The connection must be in <see cref="LocalConnections"/> already, or an entry of
    /// the worker that arrives during the call would not find it. Throws when Valkey does not answer.
    /// </summary>
    public async Task<bool> AdmitAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await registry.RegisterSessionAsync(sessionId);
        return !await ended.ContainsAsync(sessionId, cancellationToken);
    }

    /// <summary>Checks all sessions without waiting for the next time. Returns at once.</summary>
    public void CheckSoon() => Volatile.Read(ref _asked).TrySetResult();

    /// <summary>
    /// After this gateway has missed something: Valkey was away, so nobody could write, or entries were cut off before they
    /// were read. What was sent then is only in the database, and the clients have to fetch it; a session may have ended.
    /// Returns at once.
    /// </summary>
    /// <param name="reason">For the clients: a value of <c>ResyncRequiredData.reason</c>.</param>
    public void RecoverSoon(string reason)
    {
        Volatile.Write(ref _interruption, reason);
        CheckSoon();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = _interval;
        while (!stoppingToken.IsCancellationRequested)
        {
            await _asked.Task.WaitAsync(wait, time, stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Volatile.Write(ref _asked, NewSignal());
            if (!stoppingToken.IsCancellationRequested)
            {
                wait = await TryCheckAllAsync(stoppingToken) ? _interval : _retry;
            }
        }
    }

    private async Task<bool> TryCheckAllAsync(CancellationToken cancellationToken)
    {
        // Taken before the work: an interruption during it asks for another round.
        var interruption = Interlocked.Exchange(ref _interruption, null);
        try
        {
            var now = time.GetTimestamp();
            // Needs no Valkey, so it also happens while that is away.
            connections.CloseExpired(time.GetUtcNow());
            // Creates the stream again if Valkey has lost it: the worker writes only to a stream that exists.
            await registry.AnnounceAsync();
            if (time.GetElapsedTime(_lastCheck, now) > _longestGap)
            {
                connections.ReconnectAll();
            }

            if (interruption is not null)
            {
                await RestoreRoutesAsync();
            }

            foreach (var batch in connections.Sessions().Chunk(BatchSize))
            {
                await Task.WhenAll(batch.Select(async session =>
                {
                    if (!await AdmitAsync(session, cancellationToken))
                    {
                        connections.CloseSession(session);
                    }
                }));
            }

            _lastCheck = now;
            if (interruption is not null)
            {
                metrics.CountResync(interruption);
                connections.SendToAll(Frames.Write(
                    "resync_required", new { Scope = "all", Reason = interruption }, time));
            }

            return true;
        }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). The connections stay: Valkey is away (FM-13).
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, exception);
            }

            if (interruption is not null)
            {
                // Unless there has been another one, which has a reason of its own.
                Interlocked.CompareExchange(ref _interruption, interruption, null);
            }

            return false;
        }
    }

    /// <summary>They expire while nobody can extend them, and the next ping may be 25 s away.</summary>
    private async Task RestoreRoutesAsync()
    {
        foreach (var batch in connections.Open().Chunk(BatchSize))
        {
            await Task.WhenAll(batch.Select(async connection =>
            {
                var (user, device) = (connection.Identity.UserId, connection.Identity.DeviceId);
                if (!await registry.RefreshAsync(user, device, connection.Id))
                {
                    connection.Close(CloseCode.Replaced); // The device is connected to another gateway now.
                }
            }));
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [LoggerMessage(LogLevel.Warning, "The sessions of the open connections could not be checked; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
