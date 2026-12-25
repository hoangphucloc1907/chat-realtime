using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace ChatCore.Identity.Infrastructure;

internal sealed class PostgreSqlAccountStore(
    IDbContextFactory<IdentityDbContext> contexts, IOutboxWriter outbox, TimeProvider time) : IAccountStore
{
    private static readonly EventType _registered = EventType.Parse(UserRegisteredV1.EventType);
    private static readonly EventType _registrationRepeated = EventType.Parse(UserRegistrationRepeatedV1.EventType);
    private static readonly EventType _emailVerified = EventType.Parse(UserEmailVerifiedV1.EventType);
    private static readonly EventType _resetRequested = EventType.Parse(UserPasswordResetRequestedV1.EventType);

    public async Task<bool> RegisterAsync(NewAccount account, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // The unique index decides, not a query before it: two requests for one address may come at the same time.
        await database.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO identity.users (id, workspace_id, status, email, locale)
            VALUES ({account.UserId}, {account.WorkspaceId}, 'unverified', {account.Email}, {account.Locale})
            ON CONFLICT (workspace_id, email) WHERE email IS NOT NULL DO NOTHING
            """,
            cancellationToken);

        // Also for an account that was just created: every case runs the same statements, so that the time of the answer
        // shows no difference (TH-11).
        // Not found only if the existing account was deleted since the INSERT; then the client may try again.
        var userId = await FindIdAsync(account.WorkspaceId, account.Email, transaction, cancellationToken)
            ?? throw new InvalidOperationException("The account was deleted during the registration.");
        var created = userId == account.UserId;
        await AddEventAsync(
            created ? _registered : _registrationRepeated,
            userId,
            account.WorkspaceId,
            created ? new UserRegisteredV1(userId, account.Locale) : new UserRegistrationRepeatedV1(userId),
            transaction,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return created;
    }

    /// <summary>Not a LINQ query: EF Core translates one on its first use, which would make that request slower.</summary>
    private static async Task<Guid?> FindIdAsync(
        Guid workspaceId, string email, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        var npgsql = (NpgsqlTransaction)transaction.GetDbTransaction();
        await using var command = new NpgsqlCommand(
            """
            SELECT id FROM identity.users
             WHERE workspace_id = @workspace AND email OPERATOR(extensions.=) @email::extensions.citext
            """,
            npgsql.Connection,
            npgsql);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("email", email);
        return (Guid?)await command.ExecuteScalarAsync(cancellationToken);
    }

    public async Task<Guid?> FindUnverifiedAsync(byte[] tokenHash, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        return await OwnersOf(tokenHash, database).Select(user => (Guid?)user.Id).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<RegistrationCompletion> CompleteRegistrationAsync(
        byte[] tokenHash, AccountProfile profile, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var account = await OwnersOf(tokenHash, database)
            .Select(user => new { user.Id, user.WorkspaceId })
            .SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return RegistrationCompletion.InvalidToken;
        }

        if (await database.Users.AnyAsync(
            user => user.WorkspaceId == account.WorkspaceId && user.Username == profile.Username && user.Id != account.Id,
            cancellationToken))
        {
            return RegistrationCompletion.UsernameTaken;
        }

        var now = time.GetUtcNow();
        try
        {
            // Decides between requests that got here at the same time: the row is locked, and only the first finds the
            // account unverified.
            var activated = await database.Users
                .Where(user => user.Id == account.Id && user.Status == UserStatus.Unverified)
                .ExecuteUpdateAsync(
                    row => row
                        .SetProperty(user => user.Status, UserStatus.Active)
                        .SetProperty(user => user.EmailVerifiedAt, now)
                        .SetProperty(user => user.DisplayName, profile.DisplayName)
                        .SetProperty(user => user.Username, profile.Username)
                        .SetProperty(user => user.UpdatedAt, now),
                    cancellationToken);
            if (activated == 0)
            {
                return RegistrationCompletion.InvalidToken;
            }
        }
        catch (PostgresException exception) when (
            exception is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "users_username_uq" })
        {
            // Another account took it since the query above. Leaving without a commit undoes everything.
            return RegistrationCompletion.UsernameTaken;
        }

        if (!await UsernameHolds.TakeAsync(
            account.WorkspaceId, account.Id, profile.Username, (NpgsqlTransaction)transaction.GetDbTransaction(), cancellationToken))
        {
            return RegistrationCompletion.UsernameTaken;
        }

        // Replaces the password of an account that was registered before STORY-0109: whoever registered chose that one.
        await database.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO identity.credentials (user_id, password_hash, password_changed_at)
            VALUES ({account.Id}, {profile.PasswordHash}, {now})
            ON CONFLICT (user_id) DO UPDATE
               SET password_hash = excluded.password_hash, password_changed_at = excluded.password_changed_at
            """,
            cancellationToken);
        // Also the links of other e-mails.
        await database.VerificationTokens
            .Where(token => token.UserId == account.Id && token.Purpose == VerificationTokenRow.VerifyEmail
                && token.UsedAt == null)
            .ExecuteUpdateAsync(row => row.SetProperty(token => token.UsedAt, now), cancellationToken);
        await AddEventAsync(
            _emailVerified, account.Id, account.WorkspaceId, new UserEmailVerifiedV1(account.Id), transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return RegistrationCompletion.Completed;
    }

    /// <summary>The unverified account of a token that is still valid: one or none.</summary>
    private IQueryable<UserRow> OwnersOf(byte[] tokenHash, IdentityDbContext database)
    {
        var now = time.GetUtcNow();
        return
            from token in database.VerificationTokens
            join user in database.Users on token.UserId equals user.Id
            where token.TokenHash == tokenHash && token.Purpose == VerificationTokenRow.VerifyEmail
                && token.UsedAt == null && token.ExpiresAt > now && user.Status == UserStatus.Unverified
            select user;
    }

    public async Task<EmailRecipient?> FindRecipientAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        return await database.Users
            .Where(user => user.Id == userId && user.Email != null)
            .Select(user => new EmailRecipient(user.Email!, user.Locale, user.Status))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task AddVerificationTokenAsync(NewVerificationToken token, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        database.VerificationTokens.Add(RowOf(token, VerificationTokenRow.VerifyEmail, time.GetUtcNow()));
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // The status is not looked at here: what follows from it is up to the worker.
        var userId = await FindIdAsync(DefaultWorkspace.Id, email, transaction, cancellationToken);
        await AddEventAsync(
            _resetRequested,
            userId ?? UuidV7.Create(time),
            DefaultWorkspace.Id,
            new UserPasswordResetRequestedV1(userId),
            transaction,
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> ReplacePasswordResetTokenAsync(NewVerificationToken token, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // Two e-mails at the same time must not leave two valid links, and a reset must not run in between.
        await database.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM identity.users WHERE id = {token.UserId} FOR NO KEY UPDATE", cancellationToken);
        if (!await database.Users.AnyAsync(
            user => user.Id == token.UserId && user.Status == UserStatus.Active, cancellationToken))
        {
            return false;
        }

        var now = time.GetUtcNow();
        await database.VerificationTokens
            .Where(earlier => earlier.UserId == token.UserId && earlier.Purpose == VerificationTokenRow.ResetPassword
                && earlier.UsedAt == null)
            .ExecuteUpdateAsync(row => row.SetProperty(earlier => earlier.UsedAt, now), cancellationToken);
        database.VerificationTokens.Add(RowOf(token, VerificationTokenRow.ResetPassword, now));
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static VerificationTokenRow RowOf(NewVerificationToken token, string purpose, DateTimeOffset now) => new()
    {
        Id = token.Id,
        UserId = token.UserId,
        Purpose = purpose,
        TokenHash = token.Hash,
        ExpiresAt = token.ExpiresAt,
        CreatedAt = now,
    };

    private Task AddEventAsync(
        EventType type,
        Guid userId,
        Guid workspaceId,
        object data,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken) =>
        outbox.AddAsync(
            new OutboxEvent(type, userId, workspaceId, data), transaction.GetDbTransaction(), cancellationToken);
}
