using ChatCore.Identity.Contracts;
using StackExchange.Redis;

namespace ChatCore.Identity.Infrastructure;

/// <summary>The same keys as <see cref="ValkeyRevokedSessions"/>, for the roles without that one's settings and database.</summary>
internal sealed class ValkeyEndedSessions(IConnectionMultiplexer valkey, TimeProvider time) : IEndedSessions
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(2);

    public Task AddAsync(Guid sessionId, CancellationToken cancellationToken) =>
        valkey.GetDatabase().StringSetAsync(ValkeyRevokedSessions.Key(sessionId), 1, ValkeyRevokedSessions.Keep)
            .WaitAsync(_timeout, time, cancellationToken);

    public Task<bool> ContainsAsync(Guid sessionId, CancellationToken cancellationToken) =>
        valkey.GetDatabase().KeyExistsAsync(ValkeyRevokedSessions.Key(sessionId))
            .WaitAsync(_timeout, time, cancellationToken);
}
