using ChatCore.Presence.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Presence.Application;

/// <summary>Answers what the gateways could not find in Valkey: after 10 minutes, or when Valkey has lost its data.</summary>
internal sealed partial class PresenceAnswers(
    IVisibilityCache cache, Visibility visibility, TimeProvider time, ILogger<PresenceAnswers> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan _errorDelay = TimeSpan.FromSeconds(1);

    // Leaves most of the connections to the database to others.
    private static readonly ParallelOptions _few = new() { MaxDegreeOfParallelism = 4 };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = _interval;
            try
            {
                var questions = await cache.TakeQuestionsAsync();
                if (questions.Count > 0)
                {
                    await Parallel.ForEachAsync(questions, _few, async (question, _) =>
                        await visibility.RefreshAsync(question.UserId, question.IsViewer, hereAt: null, stoppingToken));
                    continue;
                }
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). The gateways ask again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                if (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, exception);
                }

                wait = _errorDelay;
            }

            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Who may see whom could not be looked up; the gateways ask again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
