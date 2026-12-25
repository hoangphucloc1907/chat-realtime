using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace ChatCore.Platform.RateLimiting;

/// <summary>
/// The shared limiter, and the one of this process while Valkey does not answer: fail open, but not without a limit
/// (OQ-019, FM-13).
/// </summary>
internal sealed partial class RateLimiter(
    ValkeyRateLimiter shared,
    LocalRateLimiter local,
    RateLimitMetrics metrics,
    TimeProvider time,
    ILogger<RateLimiter> logger) : IRateLimiter
{
    // A request must not wait long for a limiter that hangs, and not every request has to find out again.
    private static readonly TimeSpan _timeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(2);
    private long _pausedUntil;

    public async ValueTask<RateLimitDecision> AcquireAsync(
        IReadOnlyList<RateLimitKey> keys, CancellationToken cancellationToken)
    {
        var (isAnswered, decision) = await TrySharedAsync(() => shared.AcquireAsync(keys), cancellationToken);
        if (!isAnswered)
        {
            metrics.CountFallback();
            decision = local.Acquire(keys);
        }

        if (decision.RejectedBy is { } scope)
        {
            metrics.CountRejected(scope);
        }

        return decision;
    }

    public async ValueTask ReturnAsync(RateLimitKey key, CancellationToken cancellationToken)
    {
        var (isAnswered, _) = await TrySharedAsync(
            async () =>
            {
                await shared.ReturnAsync(key);
                return true;
            },
            cancellationToken);
        if (!isAnswered)
        {
            local.Return(key);
        }
    }

    /// <summary>An answer that comes after the timeout is ignored: the local limiter has decided by then.</summary>
    private async Task<(bool IsAnswered, T? Answer)> TrySharedAsync<T>(
        Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        if (time.GetUtcNow().UtcTicks < Volatile.Read(ref _pausedUntil))
        {
            return default;
        }

        try
        {
            return (true, await operation().WaitAsync(_timeout, time, cancellationToken));
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            Volatile.Write(ref _pausedUntil, (time.GetUtcNow() + _pause).UtcTicks);
            LogFallback(logger, exception);
            return default;
        }
    }

    [LoggerMessage(LogLevel.Warning, "Valkey does not answer; this process limits requests on its own")]
    private static partial void LogFallback(ILogger logger, Exception exception);
}
