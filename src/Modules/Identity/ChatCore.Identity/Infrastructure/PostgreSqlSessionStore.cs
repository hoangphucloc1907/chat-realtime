using System.Text.Json;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Handwritten SQL, because the row locks and the clock decide here. Every time comes from the clock of the database: the
/// clocks of several processes differ, and the grace of a replaced token is short.
/// </summary>
internal sealed class PostgreSqlSessionStore(NpgsqlDataSource database, IOutboxWriter outbox, IAuditLog audit)
    : ISessionStore
{
    private const string Profile = """
        u.id, u.workspace_id, u.status, u.email::text, u.email_verified_at IS NOT NULL, u.username::text,
        coalesce(u.display_name, ''), u.avatar_attachment_id, u.locale, u.presence_hidden, u.push_preview_enabled,
        u.platform_role = 'admin',
        coalesce((SELECT totp_enabled_at IS NOT NULL FROM identity.credentials WHERE user_id = u.id), false)
        """;

    private const int ProfileColumns = 13;

    private const string Active =
        "s.revoked_at IS NULL AND s.idle_expires_at > clock_timestamp() AND s.absolute_expires_at > clock_timestamp()";

    private static readonly EventType _revoked = EventType.Parse(SessionRevokedV1.EventType);

    public async Task<SignInAccount?> FindForSignInAsync(
        string email, Guid? device, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            """
            SELECT u.id, u.status, c.password_hash,
                   EXISTS (SELECT FROM identity.devices d WHERE d.id = @device AND d.user_id = u.id)
              FROM identity.users u LEFT JOIN identity.credentials c ON c.user_id = u.id
             WHERE u.workspace_id = @workspace AND u.email OPERATOR(extensions.=) @email::extensions.citext
            """);
        command.Parameters.AddWithValue("workspace", DefaultWorkspace.Id);
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("device", NpgsqlDbType.Uuid, OrNull(device));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new SignInAccount(
                reader.GetGuid(0),
                IdentityDbContext.FromColumn(reader.GetString(1)),
                await reader.IsDBNullAsync(2, cancellationToken) ? null : reader.GetString(2),
                reader.GetBoolean(3))
            : null;
    }

    public async Task RecordFailureAsync(
        Guid? user, SignInFailure failure, RequestOrigin origin, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await audit.WriteAsync(
            IdentityAudit.SignInFailed(DefaultWorkspace.Id, user, failure, origin), transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<SessionOutcome> SignInAsync(NewSession session, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // The lock lets only one sign-in of an account at a time count its sessions. It also decides against somebody who
        // suspends the account or changes the password at this moment, as long as they lock the user first, too: either
        // they wait and find the new session, or the sign-in finds their change.
        if (await LockAccountAsync(session, transaction, cancellationToken) is not { } account)
        {
            return new SessionOutcome(null, []);
        }

        var device = await SaveDeviceAsync(session, transaction, cancellationToken);
        var ended = await EndReplacedAsync(account, device, session.Origin, transaction, cancellationToken);
        await InsertAsync(session, device, transaction, cancellationToken);
        await audit.WriteAsync(
            IdentityAudit.SignInSucceeded(account.WorkspaceId, account.UserId, session.SessionId, device, session.Origin),
            transaction,
            cancellationToken);
        // Not cancelled halfway, or nobody would know whether the replaced sessions have ended.
        await transaction.CommitAsync(CancellationToken.None);
        return new SessionOutcome(
            new ActiveSession(session.SessionId, device, account, ["pwd"], session.Token, SessionLimits.Idle), ended);
    }

    public async Task<SessionOutcome> RefreshAsync(
        RefreshToken token, RequestOrigin origin, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockSessionAsync("s.refresh_family_hash = @key", token.FamilyHash, transaction, cancellationToken)
            is not { IsActive: true, Account.Status: UserStatus.Active } row)
        {
            return new SessionOutcome(null, []);
        }

        RefreshToken? current = null;
        var lifetime = row.Lifetime;
        switch (RefreshRotation.Decide(token.Hash, row.TokenHash, row.PreviousHash, row.TokenAge))
        {
            case RefreshDecision.Keep:
                // The answer has no cookie: a late one must not overwrite that of the next request, which may replace it.
                break;
            case RefreshDecision.Repeat:
                current = token.Open(row.SealedToken);
                break;
            case RefreshDecision.Rotate:
                current = token.CreateNext();
                lifetime = await ReplaceTokenAsync(row.SessionId, token, current, origin, transaction, cancellationToken);
                break;
            default:
                // Also when the client has gone: a thief must not be able to stop this by hanging up.
                await EndAsync(row, SessionRevocation.ReuseDetected, origin, transaction, CancellationToken.None);
                await transaction.CommitAsync(CancellationToken.None);
                return new SessionOutcome(null, [new EndedSession(row.SessionId, SessionRevocation.ReuseDetected)]);
        }

        await transaction.CommitAsync(cancellationToken);
        return new SessionOutcome(
            new ActiveSession(row.SessionId, row.DeviceId, row.Account, row.AuthenticationMethods, current, lifetime), []);
    }

    public async Task<IReadOnlyList<EndedSession>> SignOutAsync(
        Guid? session, RefreshToken? token, RequestOrigin origin, CancellationToken cancellationToken)
    {
        var ended = new List<EndedSession>();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        // The token first, because only it can show a reuse. One transaction each, so that never two sessions are locked.
        if (token is not null)
        {
            await EndOneAsync("s.refresh_family_hash = @key", token.FamilyHash);
        }

        if (session is { } id)
        {
            await EndOneAsync("s.id = @key", id);
        }

        return ended;

        async Task EndOneAsync(string condition, object key)
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            if (await LockSessionAsync(condition, key, transaction, cancellationToken) is not { IsRevoked: false } row)
            {
                return;
            }

            var isReuse = token is not null && key is byte[]
                && RefreshRotation.Decide(token.Hash, row.TokenHash, row.PreviousHash, row.TokenAge) is RefreshDecision.Reuse;
            var reason = isReuse ? SessionRevocation.ReuseDetected : SessionRevocation.Logout;
            await EndAsync(row, reason, origin, transaction, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            ended.Add(new EndedSession(row.SessionId, reason));
        }
    }

    /// <summary>Two statements for the reason given at <see cref="LockSessionAsync"/>.</summary>
    private static async Task<OwnAccount?> LockAccountAsync(
        NewSession session, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            $"""
            SELECT 1 FROM identity.users WHERE id = @user FOR NO KEY UPDATE;
            SELECT {Profile} FROM identity.users u
             WHERE u.id = @user AND u.status = 'active'
               AND EXISTS (SELECT FROM identity.credentials c WHERE c.user_id = u.id AND c.password_hash = @hash)
            """,
            transaction);
        command.Parameters.AddWithValue("user", session.UserId);
        command.Parameters.AddWithValue("hash", session.VerifiedHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.NextResultAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadProfile(reader) : null;
    }

    /// <summary>Returns the ID that counts. One of somebody else, or an invented one, is replaced and not reported.</summary>
    private static async Task<Guid> SaveDeviceAsync(
        NewSession session, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        if (session.DeviceId is { } known)
        {
            await using var update = Command(
                """
                UPDATE identity.devices SET name = @name, last_seen_at = clock_timestamp()
                 WHERE id = @id AND user_id = @user
                """,
                transaction);
            update.Parameters.AddWithValue("id", known);
            update.Parameters.AddWithValue("user", session.UserId);
            update.Parameters.AddWithValue("name", session.DeviceName);
            if (await update.ExecuteNonQueryAsync(cancellationToken) == 1)
            {
                return known;
            }
        }

        await using var insert = Command(
            "INSERT INTO identity.devices (id, user_id, name) VALUES (@id, @user, @name)", transaction);
        insert.Parameters.AddWithValue("id", session.NewDeviceId);
        insert.Parameters.AddWithValue("user", session.UserId);
        insert.Parameters.AddWithValue("name", session.DeviceName);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        return session.NewDeviceId;
    }

    /// <summary>The session of this device, and the oldest ones as long as there would be too many (BR-026).</summary>
    private async Task<IReadOnlyList<EndedSession>> EndReplacedAsync(
        OwnAccount account,
        Guid device,
        RequestOrigin origin,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var replaced = new List<(Guid Session, Guid Device)>();
        await using (var command = Command(
            $"""
            SELECT id, device_id FROM (
              SELECT s.id, s.device_id,
                     row_number() OVER (PARTITION BY s.device_id = @device ORDER BY s.created_at DESC, s.id DESC) AS position
                FROM identity.sessions s WHERE s.user_id = @user AND {Active}) AS active
             WHERE device_id = @device OR position >= @limit
             ORDER BY id
            """,
            transaction))
        {
            command.Parameters.AddWithValue("user", account.UserId);
            command.Parameters.AddWithValue("device", device);
            command.Parameters.AddWithValue("limit", SessionLimits.PerUser);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                replaced.Add((reader.GetGuid(0), reader.GetGuid(1)));
            }
        }

        var ended = new List<EndedSession>();
        foreach (var (session, itsDevice) in replaced)
        {
            if (await EndAsync(
                account, session, itsDevice, SessionRevocation.LimitExceeded, origin, transaction, cancellationToken))
            {
                ended.Add(new EndedSession(session, SessionRevocation.LimitExceeded));
            }
        }

        return ended;
    }

    private static async Task InsertAsync(
        NewSession session, Guid device, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            """
            INSERT INTO identity.sessions
              (id, user_id, device_id, refresh_family_hash, refresh_token_hash, refresh_issued_at, ip_last, user_agent,
               idle_expires_at, absolute_expires_at)
            VALUES (@id, @user, @device, @family, @hash, clock_timestamp(), @ip, @agent, now() + @idle, now() + @absolute)
            """,
            transaction);
        command.Parameters.AddWithValue("id", session.SessionId);
        command.Parameters.AddWithValue("user", session.UserId);
        command.Parameters.AddWithValue("device", device);
        command.Parameters.AddWithValue("family", session.Token.FamilyHash);
        command.Parameters.AddWithValue("hash", session.Token.Hash);
        command.Parameters.AddWithValue("absolute", SessionLimits.Absolute);
        AddUse(command, session.Origin);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Returns how long the new token can be used.</summary>
    private static async Task<TimeSpan> ReplaceTokenAsync(
        Guid session,
        RefreshToken replaced,
        RefreshToken next,
        RequestOrigin origin,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = Command(
            """
            UPDATE identity.sessions
               SET refresh_token_hash = @hash, previous_refresh_token_hash = @previous, refresh_token_sealed = @sealed,
                   refresh_issued_at = clock_timestamp(), last_seen_at = clock_timestamp(), ip_last = @ip,
                   user_agent = @agent, idle_expires_at = least(clock_timestamp() + @idle, absolute_expires_at)
             WHERE id = @id
            RETURNING idle_expires_at - clock_timestamp()
            """,
            transaction);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("hash", next.Hash);
        command.Parameters.AddWithValue("previous", replaced.Hash);
        command.Parameters.AddWithValue("sealed", replaced.Seal(next));
        AddUse(command, origin);
        return (TimeSpan)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static void AddUse(NpgsqlCommand command, RequestOrigin origin)
    {
        var stored = origin.ForStorage();
        command.Parameters.AddWithValue("ip", NpgsqlDbType.Inet, OrNull(stored.Address));
        command.Parameters.AddWithValue("agent", NpgsqlDbType.Text, OrNull(stored.UserAgent));
        command.Parameters.AddWithValue("idle", SessionLimits.Idle);
    }

    /// <summary>
    /// Locks the session, then reads it. Two statements, because the first may wait for another request with the same
    /// token, and only a statement that begins afterwards is sure to see what that one has written.
    /// </summary>
    /// <param name="condition">A constant of this class.</param>
    /// <param name="key">The value of @key in it.</param>
    /// <param name="transaction">Holds the lock.</param>
    /// <param name="cancellationToken">Only used before the commit.</param>
    private static async Task<SessionRow?> LockSessionAsync(
        string condition, object key, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            $"""
            SELECT 1 FROM identity.sessions s WHERE {condition} FOR NO KEY UPDATE;
            SELECT {Profile}, s.id, s.device_id, s.refresh_token_hash, s.previous_refresh_token_hash, s.refresh_token_sealed,
                   clock_timestamp() - s.refresh_issued_at, s.amr, s.idle_expires_at - clock_timestamp(),
                   s.revoked_at IS NOT NULL, {Active}
              FROM identity.sessions s JOIN identity.users u ON u.id = s.user_id WHERE {condition}
            """,
            transaction);
        command.Parameters.AddWithValue("key", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.NextResultAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        const int First = ProfileColumns;
        return new SessionRow(
            ReadProfile(reader),
            SessionId: reader.GetGuid(First),
            DeviceId: reader.GetGuid(First + 1),
            TokenHash: await reader.GetFieldValueAsync<byte[]>(First + 2, cancellationToken),
            PreviousHash: await reader.IsDBNullAsync(First + 3, cancellationToken)
                ? null
                : await reader.GetFieldValueAsync<byte[]>(First + 3, cancellationToken),
            SealedToken: await reader.IsDBNullAsync(First + 4, cancellationToken)
                ? []
                : await reader.GetFieldValueAsync<byte[]>(First + 4, cancellationToken),
            TokenAge: reader.GetTimeSpan(First + 5),
            AuthenticationMethods: await reader.GetFieldValueAsync<string[]>(First + 6, cancellationToken),
            Lifetime: reader.GetTimeSpan(First + 7),
            IsRevoked: reader.GetBoolean(First + 8),
            IsActive: reader.GetBoolean(First + 9));
    }

    private Task<bool> EndAsync(
        SessionRow session,
        SessionRevocation reason,
        RequestOrigin origin,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken) => EndAsync(
            session.Account, session.SessionId, session.DeviceId, reason, origin, transaction, cancellationToken);

    /// <summary>With audit entry and event (EVT-004); false when somebody else has ended it in the meantime.</summary>
    private async Task<bool> EndAsync(
        OwnAccount owner,
        Guid session,
        Guid device,
        SessionRevocation reason,
        RequestOrigin origin,
        NpgsqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        var code = JsonNamingPolicy.SnakeCaseLower.ConvertName(reason.ToString());
        await using var command = Command(
            """
            UPDATE identity.sessions SET revoked_at = clock_timestamp(), revoke_reason = @reason
             WHERE id = @id AND revoked_at IS NULL
            """,
            transaction);
        command.Parameters.AddWithValue("id", session);
        command.Parameters.AddWithValue("reason", code);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            return false;
        }

        await audit.WriteAsync(
            IdentityAudit.SessionRevoked(owner.WorkspaceId, owner.UserId, session, reason, origin),
            transaction,
            cancellationToken);
        await outbox.AddAsync(
            new OutboxEvent(
                _revoked, session, owner.WorkspaceId, new SessionRevokedV1(owner.UserId, session, device, code)),
            transaction,
            cancellationToken);
        return true;
    }

    private static OwnAccount ReadProfile(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        IdentityDbContext.FromColumn(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.GetBoolean(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetGuid(7),
        reader.GetString(8),
        reader.GetBoolean(9),
        reader.GetBoolean(10),
        reader.GetBoolean(11),
        reader.GetBoolean(12));

    private static NpgsqlCommand Command(string sql, NpgsqlTransaction transaction) =>
        new(sql, transaction.Connection, transaction);

    private static object OrNull(object? value) => value ?? DBNull.Value;

    private sealed record SessionRow(
        OwnAccount Account,
        Guid SessionId,
        Guid DeviceId,
        byte[] TokenHash,
        byte[]? PreviousHash,
        byte[] SealedToken,
        TimeSpan TokenAge,
        IReadOnlyList<string> AuthenticationMethods,
        TimeSpan Lifetime,
        bool IsRevoked,
        bool IsActive);
}
