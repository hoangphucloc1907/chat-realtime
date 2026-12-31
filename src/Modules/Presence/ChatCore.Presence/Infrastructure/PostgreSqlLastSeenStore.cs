using ChatCore.Presence.Application.Ports;
using Npgsql;

namespace ChatCore.Presence.Infrastructure;

internal sealed class PostgreSqlLastSeenStore(NpgsqlDataSource dataSource) : ILastSeenStore
{
    // In one order, so that two workers do not wait for each other.
    private const string Upsert = """
        INSERT INTO presence.last_seen AS stored (user_id, last_seen_at)
        SELECT * FROM unnest(@users, @times) AS each (user_id, last_seen_at) ORDER BY user_id
        ON CONFLICT (user_id) DO UPDATE SET last_seen_at = excluded.last_seen_at
          WHERE excluded.last_seen_at > stored.last_seen_at
        """;

    public async Task SaveAsync(
        IReadOnlyDictionary<Guid, DateTimeOffset> seen, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Upsert);
        command.Parameters.AddWithValue("users", seen.Keys.ToArray());
        command.Parameters.AddWithValue("times", seen.Values.Select(at => at.UtcDateTime).ToArray());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<DateTimeOffset?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT last_seen_at FROM presence.last_seen WHERE user_id = @user");
        command.Parameters.AddWithValue("user", userId);
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime at ? new DateTimeOffset(at) : null;
    }
}
