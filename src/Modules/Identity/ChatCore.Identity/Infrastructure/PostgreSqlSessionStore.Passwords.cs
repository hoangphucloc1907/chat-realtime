using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

/// <summary>A new password concerns the sessions, so it is written where they are ended.</summary>
internal sealed partial class PostgreSqlSessionStore : IPasswordStore
{
    private const string ValidReset = """
        u.status = 'active' AND EXISTS (
          SELECT FROM identity.verification_tokens t
           WHERE t.user_id = u.id AND t.token_hash = @token AND t.purpose = 'password_reset'
             AND t.used_at IS NULL AND t.expires_at > clock_timestamp())
        """;

    private static readonly EventType _passwordChanged = EventType.Parse(UserPasswordChangedV1.EventType);

    public async Task<Guid?> FindResetAsync(byte[] tokenHash, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            """
            SELECT u.id FROM identity.verification_tokens t JOIN identity.users u ON u.id = t.user_id
             WHERE t.token_hash = @token AND t.purpose = 'password_reset'
               AND t.used_at IS NULL AND t.expires_at > clock_timestamp() AND u.status = 'active'
            """);
        command.Parameters.AddWithValue("token", tokenHash);
        return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
    }

    public async Task<PasswordResetOutcome?> ResetAsync(
        Guid userId, PasswordReset reset, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockAccountAsync(
            userId, ValidReset, [new NpgsqlParameter("token", reset.TokenHash)], transaction, cancellationToken)
            is not { } account)
        {
            return null;
        }

        await WritePasswordAsync(userId, reset.PasswordHash, transaction, cancellationToken);
        Guid? device = reset.Device is { } claim
            ? await SaveDeviceAsync(userId, claim, transaction, cancellationToken)
            : null;
        var ended = await EndAllAsync(
            account, except: null, SessionRevocation.PasswordChanged, reset.Origin, transaction, cancellationToken);
        await audit.WriteAsync(
            IdentityAudit.PasswordReset(account.WorkspaceId, userId, reset.Origin), transaction, cancellationToken);
        await AnnouncePasswordAsync(account, transaction, cancellationToken);
        // Not cancelled halfway, or nobody would know which sessions have ended.
        await transaction.CommitAsync(CancellationToken.None);
        return new PasswordResetOutcome(device, ended);
    }

    public async Task<string?> FindHashAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            """
            SELECT c.password_hash FROM identity.users u JOIN identity.credentials c ON c.user_id = u.id
             WHERE u.id = @user AND u.status = 'active'
            """);
        command.Parameters.AddWithValue("user", userId);
        return (string?)await command.ExecuteScalarAsync(cancellationToken);
    }

    public Task RecordWrongPasswordAsync(
        Guid userId, Guid sessionId, RequestOrigin origin, CancellationToken cancellationToken) => WriteAuditAsync(
            IdentityAudit.PasswordChangeFailed(DefaultWorkspace.Id, userId, sessionId, origin), cancellationToken);

    public async Task<IReadOnlyList<EndedSession>?> ChangeAsync(
        PasswordChange change, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // The session as well: one that a reset or its owner has just ended must not set the password.
        if (await LockAccountAsync(
            change.UserId,
            $"""
            {HasPassword}
            AND EXISTS (SELECT FROM identity.sessions s WHERE s.id = @session AND s.user_id = u.id AND s.revoked_at IS NULL)
            """,
            [new NpgsqlParameter("hash", change.VerifiedHash), new NpgsqlParameter("session", change.SessionId)],
            transaction,
            cancellationToken) is not { } account)
        {
            return null;
        }

        await WritePasswordAsync(change.UserId, change.PasswordHash, transaction, cancellationToken);
        var ended = change.EndsOtherSessions
            ? await EndAllAsync(
                account, change.SessionId, SessionRevocation.PasswordChanged, change.Origin, transaction, cancellationToken)
            : [];
        await audit.WriteAsync(
            IdentityAudit.PasswordChanged(account.WorkspaceId, change.UserId, change.Origin), transaction, cancellationToken);
        await AnnouncePasswordAsync(account, transaction, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return ended;
    }

    /// <summary>Every link for a reset is used up, too: it was meant for the password that is replaced here.</summary>
    private static async Task WritePasswordAsync(
        Guid userId, string hash, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            """
            INSERT INTO identity.credentials (user_id, password_hash, password_changed_at)
            VALUES (@user, @hash, clock_timestamp())
            ON CONFLICT (user_id) DO UPDATE
               SET password_hash = excluded.password_hash, password_changed_at = excluded.password_changed_at;
            UPDATE identity.verification_tokens SET used_at = clock_timestamp()
             WHERE user_id = @user AND purpose = 'password_reset' AND used_at IS NULL
            """,
            transaction);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("hash", hash);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Also sessions that seem to have expired: a refresh that is running at this moment may have extended them, which
    /// shows only after waiting for it. In the order of their IDs, as in every transaction that ends several.
    /// </summary>
    private async Task<IReadOnlyList<EndedSession>> EndAllAsync(
        OwnAccount account,
        Guid? except,
        SessionRevocation reason,
        RequestOrigin origin,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var sessions = new List<(Guid Session, Guid Device)>();
        await using (var command = Command(
            "SELECT id, device_id FROM identity.sessions WHERE user_id = @user AND revoked_at IS NULL ORDER BY id",
            transaction))
        {
            command.Parameters.AddWithValue("user", account.UserId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                sessions.Add((reader.GetGuid(0), reader.GetGuid(1)));
            }
        }

        var ended = new List<EndedSession>();
        foreach (var (session, device) in sessions)
        {
            if (session != except && await EndAsync(
                account, session, device, reason, origin, transaction, cancellationToken))
            {
                ended.Add(new EndedSession(session, reason));
            }
        }

        return ended;
    }

    /// <summary>The worker tells the owner. In this transaction, so that no change goes unnoticed after a crash.</summary>
    private Task AnnouncePasswordAsync(
        OwnAccount account, NpgsqlTransaction transaction, CancellationToken cancellationToken) => outbox.AddAsync(
            new OutboxEvent(
                _passwordChanged, account.UserId, account.WorkspaceId, new UserPasswordChangedV1(account.UserId)),
            transaction,
            cancellationToken);
}
