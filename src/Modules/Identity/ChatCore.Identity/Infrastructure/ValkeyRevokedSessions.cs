using ChatCore.Identity.Application.Ports;
using Microsoft.Extensions.Logging;
using Npgsql;
using StackExchange.Redis;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Keys <c>auth:revoked:{session_id}</c> (data-model §4). While Valkey does not answer, PostgreSQL does, which has the
/// truth: REST goes on (FM-13), and nobody gets in because the list is away (coding-guidelines §6, question 15).
/// </summary>
internal sealed partial class ValkeyRevokedSessions(
    IConnectionMultiplexer valkey,
    NpgsqlDataSource database,
    TimeProvider time,
    ILogger<ValkeyRevokedSessions> logger) : IRevokedSessions
{
    // As for the rate limiter: not every request has to find out that Valkey hangs.
    private static readonly TimeSpan _timeout = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _pause = TimeSpan.FromSeconds(2);

    private long _pausedUntil;

    public async Task AddAsync(IReadOnlyCollection<Guid> sessions, CancellationToken cancellationToken)
    {
        if (sessions.Count == 0)
        {
            return;
        }

        try
        {
            // Not skipped during a pause: this is the only attempt.
            await Task.WhenAll(sessions.Select(session => valkey.GetDatabase().StringSetAsync(Key(session), 1, Keep)))
                .WaitAsync(_timeout, time, cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            LogNotListed(logger, exception);
        }
    }

    public async Task<bool> ContainsAsync(Guid session, CancellationToken cancellationToken)
    {
        if (time.GetUtcNow().UtcTicks >= Volatile.Read(ref _pausedUntil))
        {
            try
            {
                return await valkey.GetDatabase().KeyExistsAsync(Key(session)).WaitAsync(_timeout, time, cancellationToken);
            }
            catch (Exception exception) when (exception is RedisException or TimeoutException)
            {
                Volatile.Write(ref _pausedUntil, (time.GetUtcNow() + _pause).UtcTicks);
                LogFallback(logger, exception);
            }
        }

        await using var command = database.CreateCommand(
            "SELECT NOT EXISTS (SELECT FROM identity.sessions WHERE id = @id AND revoked_at IS NULL)");
        command.Parameters.AddWithValue("id", session);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// Until the last access token is refused anyway: the longest lifetime that can be configured, because the worker, which
    /// writes the same keys, does not know the setting of the api. The margin is for a token that was signed while the
    /// session ended.
    /// </summary>
    public static TimeSpan Keep { get; } =
        TimeSpan.FromMinutes(AccessTokenOptions.MaxMinutes) + JwtAccessTokens.ClockSkew + TimeSpan.FromSeconds(30);

    public static RedisKey Key(Guid session) => $"auth:revoked:{session}";

    [LoggerMessage(LogLevel.Warning, "Valkey does not answer; PostgreSQL is asked whether sessions have ended")]
    private static partial void LogFallback(ILogger logger, Exception exception);

    [LoggerMessage(LogLevel.Warning, "A session has ended, but Valkey did not store it; the worker will do it when it handles the event")]
    private static partial void LogNotListed(ILogger logger, Exception exception);
}
