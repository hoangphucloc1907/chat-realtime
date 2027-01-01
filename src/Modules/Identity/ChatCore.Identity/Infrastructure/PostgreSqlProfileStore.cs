using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Identity.Infrastructure;

/// <summary>Handwritten SQL, because the row lock and the clock of the database decide here, as for sessions.</summary>
internal sealed class PostgreSqlProfileStore(NpgsqlDataSource database, IOutboxWriter outbox) : IProfileStore
{
    private static readonly EventType _updated = EventType.Parse(UserProfileUpdatedV1.EventType);

    public async Task<OwnAccount?> FindAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand(
            $"SELECT {OwnAccountRow.Columns} FROM identity.users u WHERE u.id = @user AND u.status = 'active'");
        command.Parameters.AddWithValue("user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? OwnAccountRow.Read(reader) : null;
    }

    public async Task<OwnAccount?> UpdateAsync(Guid userId, ProfileChange change, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockAsync(userId, transaction, cancellationToken) is not var (current, _))
        {
            return null;
        }

        var updated = current with
        {
            DisplayName = change.DisplayName ?? current.DisplayName,
            AvatarAttachmentId = change.Avatar is { } avatar ? avatar.AttachmentId : current.AvatarAttachmentId,
            Locale = change.Locale ?? current.Locale,
            IsPresenceHidden = change.IsPresenceHidden ?? current.IsPresenceHidden,
            IsPushPreviewEnabled = change.IsPushPreviewEnabled ?? current.IsPushPreviewEnabled,
        };
        if (updated == current)
        {
            return current;
        }

        await using (var command = Command(
            """
            UPDATE identity.users
               SET display_name = @name, avatar_attachment_id = @avatar, locale = @locale, presence_hidden = @hidden,
                   push_preview_enabled = @preview, updated_at = clock_timestamp()
             WHERE id = @user
            """,
            transaction))
        {
            command.Parameters.AddWithValue("user", userId);
            command.Parameters.AddWithValue("name", updated.DisplayName);
            command.Parameters.AddWithValue(
                "avatar", NpgsqlDbType.Uuid, updated.AvatarAttachmentId is { } picture ? picture : DBNull.Value);
            command.Parameters.AddWithValue("locale", updated.Locale);
            command.Parameters.AddWithValue("hidden", updated.IsPresenceHidden);
            command.Parameters.AddWithValue("preview", updated.IsPushPreviewEnabled);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await AnnounceAsync(current, updated, transaction, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return updated;
    }

    public async Task<UsernameOutcome> ChangeUsernameAsync(
        Guid userId, string username, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // The lock lets the changes of one person happen one after the other, so the second one finds the first.
        if (await LockAsync(userId, transaction, cancellationToken) is not var (current, wait))
        {
            return new UsernameOutcome(UsernameChange.NoAccount);
        }

        if (current.Username == username)
        {
            return new UsernameOutcome(UsernameChange.Unchanged, current);
        }

        if (current.Username is not null && wait > TimeSpan.Zero)
        {
            return new UsernameOutcome(UsernameChange.TooEarly, Wait: wait);
        }

        if (!await TryWriteAsync(current, username, transaction, cancellationToken)
            || !await UsernameHolds.TakeAsync(current.WorkspaceId, userId, username, transaction, cancellationToken))
        {
            return new UsernameOutcome(UsernameChange.Taken); // Leaving without a commit undoes everything.
        }

        if (current.Username is { } old)
        {
            await UsernameHolds.AddAsync(current.WorkspaceId, userId, old, transaction, cancellationToken);
        }

        var updated = current with { Username = username };
        await AnnounceAsync(current, updated, transaction, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return new UsernameOutcome(UsernameChange.Changed, updated);
    }

    /// <summary>False when somebody else has the username.</summary>
    private static async Task<bool> TryWriteAsync(
        OwnAccount current, string username, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            """
            UPDATE identity.users
               SET username = @username, updated_at = clock_timestamp(),
                   username_changed_at = CASE WHEN @is_first THEN username_changed_at ELSE clock_timestamp() END
             WHERE id = @user
            """,
            transaction);
        command.Parameters.AddWithValue("user", current.UserId);
        command.Parameters.AddWithValue("username", username);
        command.Parameters.AddWithValue("is_first", current.Username is null);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (PostgresException exception) when (
            exception is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "users_username_uq" }
                or { SqlState: PostgresErrorCodes.DeadlockDetected })
        {
            // A deadlock means that two people want each other's username at the same moment: both are taken.
            return false;
        }
    }

    /// <summary>
    /// Locks the account, then reads it, with the time until the username may be changed. Two statements, because only one
    /// that begins after the wait for the lock is sure to see what another request has written.
    /// </summary>
    private static async Task<(OwnAccount Account, TimeSpan Wait)?> LockAsync(
        Guid userId, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = Command(
            $"""
            SELECT 1 FROM identity.users WHERE id = @user FOR NO KEY UPDATE;
            SELECT {OwnAccountRow.Columns},
                   coalesce(u.username_changed_at + @interval - clock_timestamp(), interval '0')
              FROM identity.users u WHERE u.id = @user AND u.status = 'active'
            """,
            transaction);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("interval", Username.ChangeInterval);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.NextResultAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (OwnAccountRow.Read(reader), reader.GetTimeSpan(OwnAccountRow.Count))
            : null;
    }

    /// <summary>Only what the schema of EVT-003 lists: language and push preview concern nobody else.</summary>
    private async Task AnnounceAsync(
        OwnAccount before, OwnAccount after, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        var changed = new List<string>();
        AddIf(before.DisplayName != after.DisplayName, "display_name");
        AddIf(before.Username != after.Username, "username");
        AddIf(before.AvatarAttachmentId != after.AvatarAttachmentId, "avatar");
        AddIf(before.IsPresenceHidden != after.IsPresenceHidden, "presence_hidden");
        if (changed.Count > 0)
        {
            await outbox.AddAsync(
                new OutboxEvent(
                    _updated, after.UserId, after.WorkspaceId, new UserProfileUpdatedV1(after.UserId, changed)),
                transaction,
                cancellationToken);
        }

        void AddIf(bool isChanged, string field)
        {
            if (isChanged)
            {
                changed.Add(field);
            }
        }
    }

    private static NpgsqlCommand Command(string sql, NpgsqlTransaction transaction) =>
        new(sql, transaction.Connection, transaction);
}
