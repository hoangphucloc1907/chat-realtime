using ChatCore.Notification.Application.Ports;
using ChatCore.Platform.Identity;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Notification.Infrastructure;

internal sealed class PostgreSqlPushSubscriptionStore(NpgsqlDataSource database) : IPushSubscriptionStore
{
    /// <summary>One request of a person after the other, or two browsers at once could both pass the limit.</summary>
    private const string Lock = "SELECT pg_advisory_xact_lock(hashtextextended('push:' || @user, 0))";

    private const string Save = """
        INSERT INTO notification.push_subscriptions AS stored (id, user_id, device_id, session_id, endpoint, p256dh, auth)
        VALUES (@id, @user, @device, @session, @endpoint, @p256dh, @auth)
        ON CONFLICT (endpoint) DO UPDATE SET
          id = CASE WHEN stored.user_id = excluded.user_id THEN stored.id ELSE excluded.id END,
          created_at = CASE WHEN stored.user_id = excluded.user_id THEN stored.created_at ELSE now() END,
          user_id = excluded.user_id, device_id = excluded.device_id, session_id = excluded.session_id,
          p256dh = excluded.p256dh, auth = excluded.auth, confirmed_at = now(), failure_count = 0,
          retry_at = CASE WHEN stored.user_id = excluded.user_id THEN stored.retry_at END
        RETURNING id
        """;

    /// <summary>A browser has one address; an older one of the same device is worth nothing any more.</summary>
    private const string Tidy = """
        DELETE FROM notification.push_subscriptions
         WHERE user_id = @user AND id <> @id
           AND (device_id = @device OR id IN (
             SELECT id FROM notification.push_subscriptions WHERE user_id = @user AND id <> @id AND device_id <> @device
              ORDER BY confirmed_at DESC, id DESC OFFSET @others))
        """;

    public async Task<Guid> SaveAsync(
        Guid id, Caller caller, PushAddress address, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var turn = new NpgsqlCommand(Lock, connection, transaction))
        {
            turn.Parameters.AddWithValue("user", caller.UserId.ToString());
            await turn.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var save = new NpgsqlCommand(Save, connection, transaction);
        save.Parameters.AddWithValue("id", id);
        save.Parameters.AddWithValue("user", caller.UserId);
        save.Parameters.AddWithValue("device", caller.DeviceId);
        save.Parameters.AddWithValue("session", caller.SessionId);
        save.Parameters.AddWithValue("endpoint", address.Endpoint);
        save.Parameters.AddWithValue("p256dh", address.P256dh);
        save.Parameters.AddWithValue("auth", address.Auth);
        var stored = (Guid)(await save.ExecuteScalarAsync(cancellationToken))!;

        await using var tidy = new NpgsqlCommand(Tidy, connection, transaction);
        tidy.Parameters.AddWithValue("id", stored);
        tidy.Parameters.AddWithValue("user", caller.UserId);
        tidy.Parameters.AddWithValue("device", caller.DeviceId);
        tidy.Parameters.AddWithValue("others", limit - 1);
        await tidy.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return stored;
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            "DELETE FROM notification.push_subscriptions WHERE id = @id AND user_id = @user");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("user", userId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task DeleteOfSessionAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            "DELETE FROM notification.push_subscriptions WHERE session_id = @session");
        command.Parameters.AddWithValue("session", sessionId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SubscribedBrowser>> FindAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("""
            SELECT id, user_id, session_id, endpoint, p256dh, auth, retry_at
              FROM notification.push_subscriptions WHERE user_id = ANY(@users) AND provider = 'webpush'
            """);
        command.Parameters.AddWithValue("users", userIds.ToArray());
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        var found = new List<SubscribedBrowser>();
        while (await row.ReadAsync(cancellationToken))
        {
            found.Add(ToBrowser(row));
        }

        return found;
    }

    private static SubscribedBrowser ToBrowser(NpgsqlDataReader row) => new(
        row.GetGuid(0),
        row.GetGuid(1),
        row.GetGuid(2),
        new PushAddress(row.GetString(3), row.GetString(4), row.GetString(5)),
        row.IsDBNull(6) ? null : new DateTimeOffset(row.GetDateTime(6)));

    public async Task DeleteAsync(IReadOnlyCollection<SubscribedBrowser> browsers, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("""
            DELETE FROM notification.push_subscriptions stored
             USING unnest(@ids, @sessions) AS gone (id, session_id)
             WHERE stored.id = gone.id AND stored.session_id = gone.session_id
            """);
        command.Parameters.AddWithValue("ids", browsers.Select(browser => browser.Id).ToArray());
        command.Parameters.AddWithValue("sessions", browsers.Select(browser => browser.SessionId).ToArray());
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordAsync(
        IReadOnlyCollection<Attempt> attempts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // In the order of the IDs, so that two looks at the same person do not wait for each other.
        await using var command = database.CreateCommand("""
            WITH attempt AS (
              SELECT s.id, a.is_reached, a.retry_at
                FROM notification.push_subscriptions s
                JOIN unnest(@ids, @reached, @retry) AS a (id, is_reached, retry_at) ON a.id = s.id
               ORDER BY s.id FOR UPDATE OF s
            )
            UPDATE notification.push_subscriptions stored
               SET last_success_at = CASE WHEN a.is_reached THEN @now ELSE stored.last_success_at END,
                   failure_count = CASE WHEN a.is_reached THEN 0 ELSE stored.failure_count + 1 END,
                   retry_at = greatest(
                     -- What another look at the same person was told in the meantime.
                     CASE WHEN stored.retry_at > @now THEN stored.retry_at END, a.retry_at)
              FROM attempt a WHERE stored.id = a.id
            """);
        command.Parameters.AddWithValue("ids", attempts.Select(attempt => attempt.Id).ToArray());
        command.Parameters.AddWithValue("reached", attempts.Select(attempt => attempt.IsReached).ToArray());
        command.Parameters.AddWithValue(
            "retry",
            NpgsqlDbType.Array | NpgsqlDbType.TimestampTz,
            attempts.Select(attempt => attempt.RetryAt?.UtcDateTime).ToArray());
        command.Parameters.AddWithValue("now", now.UtcDateTime);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
