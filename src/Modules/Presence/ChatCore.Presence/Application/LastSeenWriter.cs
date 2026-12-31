using ChatCore.Identity.Contracts;
using ChatCore.Presence.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Presence.Application;

/// <summary>
/// Takes what the gateways have noted in Valkey and stores it, because they do not access PostgreSQL (ADR-0004). A note is
/// removed only afterwards, so nothing is lost when a worker stops halfway. About people who hide nothing is stored.
/// </summary>
internal sealed partial class LastSeenWriter(
    IPresenceStore presence,
    ILastSeenStore lastSeen,
    IHiddenPeople hidden,
    TimeProvider time,
    ILogger<LastSeenWriter> logger) : BackgroundService
{
    private const int BatchSize = 500;
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await WriteAsync(stoppingToken) == BatchSize)
                {
                }
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). The notes stay until they are stored.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, exception);
                }
            }

            await Task.Delay(_interval, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task<int> WriteAsync(CancellationToken cancellationToken)
    {
        var unsaved = await presence.ReadUnsavedAsync(BatchSize);
        if (unsaved.Count > 0)
        {
            var hiding = await hidden.FindAsync([.. unsaved.Keys], cancellationToken);
            await lastSeen.SaveAsync(
                unsaved.Where(each => !hiding.Contains(each.Key)).ToDictionary(), cancellationToken);
            await presence.RemoveUnsavedAsync(unsaved);
        }

        return unsaved.Count;
    }

    [LoggerMessage(LogLevel.Warning, "When people were last seen could not be stored; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
