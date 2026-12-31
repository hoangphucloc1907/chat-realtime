using System.Collections.Concurrent;
using System.Threading.Channels;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Presence.Application;

/// <summary>
/// Reports the connections of this gateway to the store, and settles whoever is due, also people of other gateways: that is
/// how somebody goes offline whose gateway was killed (message-flows F08). Reports wait in a queue with a limit, so a slow
/// Valkey holds up neither a connection nor its messages; one that is left out is made up for by the next ping, or the
/// connection runs out.
/// </summary>
internal sealed partial class PresenceTracker(
    IPresenceStore store, PresenceMetrics metrics, TimeProvider time, ILogger<PresenceTracker> logger)
    : BackgroundService, IPresenceConnections
{
    private const int BatchSize = 200;

    // Assumption: half of the connections a gateway may have, for the moment when all of them come at once.
    private const int MaxWaiting = 10_000;
    private static readonly TimeSpan _shortest = TimeSpan.FromMilliseconds(10);
    private readonly ConcurrentDictionary<Guid, Guid> _userByConnection = new();
    private readonly Channel<Report> _reports = Channel.CreateBounded<Report>(
        new BoundedChannelOptions(MaxWaiting) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private volatile bool _isInterrupted;

    public void Seen(Guid userId, Guid connectionId)
    {
        _userByConnection[connectionId] = userId;
        _reports.Writer.TryWrite(new Report(userId, connectionId, IsOpen: true));
    }

    public void Closed(Guid userId, Guid connectionId)
    {
        if (_userByConnection.TryRemove(connectionId, out _))
        {
            _reports.Writer.TryWrite(new Report(userId, connectionId, IsOpen: false));
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // The web server has stopped before, so every connection has said that it is closed.
        while (!cancellationToken.IsCancellationRequested && _reports.Reader.TryPeek(out _) && await TryReportAsync())
        {
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ReportAsync(stoppingToken), SweepAsync(stoppingToken));

    private async Task ReportAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _reports.Reader.WaitToReadAsync(stoppingToken))
            {
                await TryReportAsync();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // StopAsync reports the rest.
        }
    }

    private async Task<bool> TryReportAsync()
    {
        // Of several reports about a connection only the last one counts, so they can be sent at the same time.
        var batch = new Dictionary<Guid, Report>();
        while (batch.Count < BatchSize && _reports.Reader.TryRead(out var report))
        {
            batch[report.ConnectionId] = report;
        }

        return await TryAsync(() => SendAsync(batch.Values));
    }

    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        var quietUntil = DateTimeOffset.MinValue;
        var lastSuccess = time.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = PresenceRules.SweepInterval;
            if (_isInterrupted && await TryAsync(SeeAllAsync))
            {
                // While Valkey was away nobody could extend anything. The other gateways have to report theirs first, or
                // everybody there would go offline and come back; after a longer time their clients try to connect up to
                // a minute apart.
                _isInterrupted = false;
                var now = time.GetUtcNow();
                quietUntil = now + (now - lastSuccess > PresenceRules.ShortInterruption
                    ? PresenceRules.ConnectionLifetime
                    : PresenceRules.Grace);
            }

            if (!_isInterrupted && time.GetUtcNow() >= quietUntil)
            {
                await TryAsync(async () =>
                {
                    var now = time.GetUtcNow();
                    var sweep = await store.SettleDueAsync(now);
                    metrics.CountPublishes(sweep.Changes);
                    lastSuccess = now;
                    wait = !sweep.IsComplete ? TimeSpan.Zero
                        : sweep.NextAt - now is { } next && next < wait ? next
                        : wait;
                });
            }

            // At least a moment, whatever the clocks say.
            await Task.Delay(wait > _shortest ? wait : _shortest, time, stoppingToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task SeeAllAsync()
    {
        foreach (var batch in _userByConnection.Chunk(BatchSize))
        {
            await SendAsync(batch.Select(each => new Report(each.Value, each.Key, IsOpen: true)));
        }
    }

    private async Task SendAsync(IEnumerable<Report> reports)
    {
        var now = time.GetUtcNow();
        var changes = await Task.WhenAll(reports.Select(async report =>
        {
            if (report.IsOpen)
            {
                return await store.SeeAsync(report.UserId, report.ConnectionId, now);
            }

            await store.CloseAsync(report.UserId, report.ConnectionId, now);
            return false;
        }));
        metrics.CountPublishes(changes.Count(hasChanged => hasChanged));
    }

    private async Task<bool> TryAsync(Func<Task> operation)
    {
        try
        {
            await operation();
            return true;
        }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). Valkey is away, and messages go on without it.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            if (!_isInterrupted)
            {
                LogInterrupted(logger, exception);
            }

            _isInterrupted = true;
            return false;
        }
    }

    private readonly record struct Report(Guid UserId, Guid ConnectionId, bool IsOpen);

    [LoggerMessage(LogLevel.Warning, "Who is online cannot be updated; trying again")]
    private static partial void LogInterrupted(ILogger logger, Exception exception);
}
