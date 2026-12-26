using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

/// <summary>Signing out other devices ends sessions in the same way as a new password does.</summary>
internal sealed partial class PostgreSqlSessionStore : ISessionList
{
    private const string CallerIsActive = $"""
        u.status = 'active'
        AND EXISTS (SELECT FROM identity.sessions s WHERE s.id = @caller AND s.user_id = u.id AND {Active})
        """;

    public async Task<IReadOnlyList<SessionEntry>> ListAsync(Guid user, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            $"""
            SELECT s.id, d.name, s.user_agent, s.created_at, s.last_seen_at
              FROM identity.sessions s JOIN identity.devices d ON d.id = s.device_id
             WHERE s.user_id = @user AND {Active}
            """);
        command.Parameters.AddWithValue("user", user);
        var sessions = new List<SessionEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sessions.Add(new SessionEntry(
                reader.GetGuid(0),
                reader.GetString(1),
                await reader.IsDBNullAsync(2, cancellationToken) ? null : reader.GetString(2),
                reader.GetDateTime(3),
                reader.GetDateTime(4)));
        }

        return sessions;
    }

    public async Task<RemoteSignOut> EndAsync(
        Guid user, Guid caller, Guid session, RequestOrigin origin, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockAccountAsync(
            user, CallerIsActive, [new NpgsqlParameter("caller", caller)], transaction, cancellationToken)
            is not { } account)
        {
            return new RemoteSignOut(RemoteSignOutResult.CallerEnded, []);
        }

        if (await FindDeviceAsync(user, session, transaction, cancellationToken) is not { } device)
        {
            return new RemoteSignOut(RemoteSignOutResult.NotFound, []);
        }

        var isEnded = await EndAsync(
            account, session, device, SessionRevocation.RemoteLogout, origin, transaction, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return new RemoteSignOut(
            RemoteSignOutResult.Done, isEnded ? [new EndedSession(session, SessionRevocation.RemoteLogout)] : []);
    }

    public async Task<RemoteSignOut> EndOthersAsync(
        Guid user, Guid caller, RequestOrigin origin, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockAccountAsync(
            user, CallerIsActive, [new NpgsqlParameter("caller", caller)], transaction, cancellationToken)
            is not { } account)
        {
            return new RemoteSignOut(RemoteSignOutResult.CallerEnded, []);
        }

        var ended = await EndAllAsync(
            account, caller, SessionRevocation.RemoteLogout, origin, transaction, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return new RemoteSignOut(RemoteSignOutResult.Done, ended);
    }

    /// <summary>Null when the account has no such session. One that has ended still counts, so that a repetition works.</summary>
    private static async Task<Guid?> FindDeviceAsync(
        Guid user, Guid session, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            "SELECT device_id FROM identity.sessions WHERE id = @id AND user_id = @user", transaction);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("user", user);
        return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
    }
}
