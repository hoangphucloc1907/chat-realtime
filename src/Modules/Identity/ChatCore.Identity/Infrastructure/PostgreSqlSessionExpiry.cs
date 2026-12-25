using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.Identity;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

/// <summary>The same conditions as for a refresh. A caller with a development token has no row.</summary>
internal sealed class PostgreSqlSessionExpiry(
    NpgsqlDataSource database, IOptions<DevTokenOptions> devTokens, TimeProvider time) : ISessionExpiry
{
    public async Task<DateTimeOffset?> FindAsync(Caller caller, CancellationToken cancellationToken)
    {
        if (devTokens.Value.DevTokens && DevToken.IsFrom(caller))
        {
            return time.GetUtcNow() + TimeSpan.FromDays(1);
        }

        await using var command = database.CreateCommand(
            """
            SELECT least(s.idle_expires_at, s.absolute_expires_at)
              FROM identity.sessions s JOIN identity.users u ON u.id = s.user_id
             WHERE s.id = @id AND s.revoked_at IS NULL AND u.status = 'active'
               AND least(s.idle_expires_at, s.absolute_expires_at) > clock_timestamp()
            """);
        command.Parameters.AddWithValue("id", caller.SessionId);
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime expiresAt
            ? new DateTimeOffset(expiresAt)
            : null;
    }
}
