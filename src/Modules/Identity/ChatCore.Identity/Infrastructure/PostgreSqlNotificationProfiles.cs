using ChatCore.Identity.Contracts;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

internal sealed class PostgreSqlNotificationProfiles(
    NpgsqlDataSource database, IOptions<DevTokenOptions> devTokens) : INotificationProfiles
{
    // A development token has no session, which is no reason to end anything while such tokens are accepted.
    private const string FindEnded = """
        SELECT asked.id
          FROM unnest(@ids) AS asked (id)
          LEFT JOIN identity.sessions s ON s.id = asked.id
         WHERE (s.id IS NULL AND NOT @dev_tokens)
            OR s.revoked_at IS NOT NULL
            OR least(s.idle_expires_at, s.absolute_expires_at) <= clock_timestamp()
        """;

    public async Task<IReadOnlyDictionary<Guid, NotificationProfile>> FindAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            "SELECT id, locale, push_preview_enabled FROM identity.users WHERE id = ANY(@ids) AND status = 'active'");
        command.Parameters.AddWithValue("ids", userIds.ToArray());
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        var found = new Dictionary<Guid, NotificationProfile>();
        while (await row.ReadAsync(cancellationToken))
        {
            found.Add(row.GetGuid(0), new NotificationProfile(row.GetString(1), row.GetBoolean(2)));
        }

        return found;
    }

    public async Task<IReadOnlySet<Guid>> FindEndedSessionsAsync(
        IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(FindEnded);
        command.Parameters.AddWithValue("ids", sessionIds.ToArray());
        command.Parameters.AddWithValue("dev_tokens", devTokens.Value.DevTokens);
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        var ended = new HashSet<Guid>();
        while (await row.ReadAsync(cancellationToken))
        {
            ended.Add(row.GetGuid(0));
        }

        return ended;
    }
}
