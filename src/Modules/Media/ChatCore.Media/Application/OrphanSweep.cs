using ChatCore.Media.Application.Ports;
using ChatCore.Media.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Application;

/// <summary>
/// Deletes uploaded objects that no record names, two days after they were written (ADR-0012 §7): what a form wrote a
/// second time after the file was checked, and copies that a crash has left. Once a day, and soon after the start, so that
/// it also happens where processes do not run for long.
/// </summary>
internal sealed partial class OrphanSweep(
    ILeftoverStore store, IObjectStorage storage, TimeProvider time, ILogger<OrphanSweep> logger) : BackgroundService
{
    private static readonly TimeSpan _pauseAtStart = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var wait = _pauseAtStart;
        while (true)
        {
            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await RunAsync(stoppingToken);
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). What is left is found tomorrow.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, exception);
                }
            }

            wait = _interval;
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        string? next = null;
        do
        {
            (var objects, next) = await storage.ListAsync(next, cancellationToken);
            var old = objects.Where(each => time.GetUtcNow() - each.WrittenAt > UnattachedFiles.OrphanLifetime)
                .Select(each => each.Key).ToList();
            foreach (var key in await store.FindUnknownAsync(old, cancellationToken))
            {
                await storage.DeleteAsync(key, cancellationToken);
            }
        }
        while (next is not null);
    }

    [LoggerMessage(LogLevel.Warning, "Objects that nothing refers to could not be deleted")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
