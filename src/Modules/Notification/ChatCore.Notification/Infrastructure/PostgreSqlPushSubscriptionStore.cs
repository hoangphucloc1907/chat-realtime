using ChatCore.Notification.Application.Ports;
using ChatCore.Platform.Identity;
using Npgsql;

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
          p256dh = excluded.p256dh, auth = excluded.auth, confirmed_at = now(), failure_count = 0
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
}
