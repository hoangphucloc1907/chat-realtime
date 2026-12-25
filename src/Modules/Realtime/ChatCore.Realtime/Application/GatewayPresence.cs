using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Realtime.Application;

/// <summary>Keeps the liveness key of this gateway fresh, and closes the connections when the process stops.</summary>
internal sealed partial class GatewayPresence(
    IConnectionRegistry registry,
    LocalConnections connections,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<GatewayPresence> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _retry = TimeSpan.FromSeconds(1);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // Before the first connection is accepted, or its first messages would be skipped.
        await TryAnnounceAsync();
        // Not in StopAsync: the web server stops first, and it waits for the open connections.
        lifetime.ApplicationStopping.Register(() => connections.CloseAll(CloseCode.GoingAway));
        await base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        try
        {
            await registry.WithdrawAsync();
        }
#pragma warning disable CA1031 // The keys expire by themselves.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(logger, exception);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = _interval;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (!stoppingToken.IsCancellationRequested)
            {
                wait = await TryAnnounceAsync() ? _interval : _retry;
            }
        }
    }

    private async Task<bool> TryAnnounceAsync()
    {
        try
        {
            await registry.AnnounceAsync();
            return true;
        }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27).
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(logger, exception);
            return false;
        }
    }

    [LoggerMessage(LogLevel.Warning, "The liveness key of this gateway could not be updated")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
