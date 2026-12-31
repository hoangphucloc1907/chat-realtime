using ChatCore.Media.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Application;

/// <summary>
/// Deletes uploads that were refused or that a processed copy has replaced: the original of a picture says where it was
/// taken (FR-043). Runs in the api, because the worker, which decodes files that nobody trusts, may not change uploads
/// (ADR-0021 §3).
/// </summary>
internal sealed partial class LeftoverRemover(
    ILeftoverStore store, IObjectStorage storage, TimeProvider time, ILogger<LeftoverRemover> logger) : BackgroundService
{
    private const int BatchSize = 50;
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await store.DeleteAsync(
                    BatchSize, leftover => storage.DeleteAsync(leftover.ObjectKey, stoppingToken), stoppingToken) == BatchSize)
                {
                }
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). They stay in the table until they are deleted.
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

    [LoggerMessage(LogLevel.Warning, "Uploads that are not needed any more could not be deleted; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
