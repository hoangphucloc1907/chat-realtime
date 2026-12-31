using System.Collections.Concurrent;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Presence.Application;

/// <summary>
/// Brings the times at which a page was visible to the store, without holding up a connection. Only the last time of each
/// device waits, so there are never more of them than devices, and none can take the place of a later one. After an
/// interruption they are written as they were: whoever had the page in front of them counts again at once.
/// </summary>
internal sealed partial class PageActivity(IActivityStore store, TimeProvider time, ILogger<PageActivity> logger)
    : BackgroundService, IPageActivity
{
    private const int BatchSize = 200;
    private static readonly TimeSpan _pauseAfterFailure = TimeSpan.FromSeconds(1);
    private readonly ConcurrentDictionary<(Guid User, Guid Device), DateTimeOffset> _waiting = new();
    private readonly SemaphoreSlim _hasWork = new(0, 1);
    private bool _isInterrupted;

    public void Visible(Guid userId, Guid deviceId)
    {
        _waiting[(userId, deviceId)] = time.GetUtcNow();
        Wake();
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await TrySaveAsync();
    }

    public override void Dispose()
    {
        _hasWork.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await _hasWork.WaitAsync(stoppingToken);
                if (!await TrySaveAsync())
                {
                    await Task.Delay(_pauseAfterFailure, time, stoppingToken);
                    Wake();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // StopAsync writes the rest.
        }
    }

    private void Wake()
    {
        try
        {
            _hasWork.Release();
        }
        catch (SemaphoreFullException)
        {
            // It looks at everything that waits anyway.
        }
    }

    private async Task<bool> TrySaveAsync()
    {
        foreach (var batch in _waiting.Keys.Chunk(BatchSize))
        {
            var pages = new List<VisiblePage>(batch.Length);
            foreach (var key in batch)
            {
                // One that is too old says nothing any more.
                if (_waiting.TryRemove(key, out var at) && PresenceRules.IsActive(at, time.GetUtcNow()))
                {
                    pages.Add(new VisiblePage(key.User, key.Device, at));
                }
            }

            try
            {
                await store.SaveAsync(pages);
                _isInterrupted = false;
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27). Valkey is away, and messages go on without it.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                foreach (var page in pages)
                {
                    _waiting.TryAdd((page.UserId, page.DeviceId), page.At); // Unless there is a later one by now.
                }

                if (!_isInterrupted)
                {
                    LogInterrupted(logger, exception);
                }

                _isInterrupted = true;
                return false;
            }
        }

        return true;
    }

    [LoggerMessage(LogLevel.Warning, "Who has the page in front of them cannot be noted; trying again")]
    private static partial void LogInterrupted(ILogger logger, Exception exception);
}
