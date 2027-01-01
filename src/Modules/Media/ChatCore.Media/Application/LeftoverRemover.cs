using ChatCore.Media.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Application;

/// <summary>
/// Deletes objects that nobody needs any more, above all the originals of pictures, which say where they were taken
/// (FR-043). The api does it for uploads and the worker for processed copies: each role may change only its own bucket
/// (ADR-0021 §3), and the worker decodes files that nobody trusts.
/// </summary>
internal sealed partial class LeftoverRemover(
    LeftoverKind kind,
    Func<Leftover, CancellationToken, Task> delete,
    ILeftoverStore store,
    TimeProvider time, ILogger<LeftoverRemover> logger) : BackgroundService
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
                    kind, BatchSize, leftover => delete(leftover, stoppingToken), stoppingToken) == BatchSize)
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

    [LoggerMessage(LogLevel.Warning, "Objects that are not needed any more could not be deleted; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
