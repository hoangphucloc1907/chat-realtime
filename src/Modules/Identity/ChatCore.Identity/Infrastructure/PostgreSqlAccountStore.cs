using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Events;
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
    private static readonly EventType _verificationRequested = EventType.Parse(UserVerificationRequestedV1.EventType);
    private static readonly EventType _emailVerified = EventType.Parse(UserEmailVerifiedV1.EventType);

    public async Task<bool> RegisterAsync(NewAccount account, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // The unique index decides, not a query before it: two requests for one address may come at the same time.
        var created = await database.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO identity.users (id, workspace_id, status, email, display_name, locale)
            VALUES ({account.UserId}, {account.WorkspaceId}, 'unverified', {account.Email}, {account.DisplayName}, {account.Locale})
            ON CONFLICT (workspace_id, email) WHERE email IS NOT NULL DO NOTHING
            """,
            cancellationToken) == 1;

        // From here on both cases have the same number of statements, so that the time of the answer shows no difference
        // (TH-11): one for the account, one for the event, and the commit.
        if (created)
        {
            await database.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO identity.credentials (user_id, password_hash, password_changed_at)
                VALUES ({account.UserId}, {account.PasswordHash}, now())
                """,
                cancellationToken);
            await AddEventAsync(
                _registered, account.UserId, account.WorkspaceId, new UserRegisteredV1(account.UserId, account.Locale),
                transaction, cancellationToken);
        }
        else
        {
            // Not found only if the account was deleted since the statement above; then the request fails and the client
            // may try again.
            var existing = await FindIdAsync(account, transaction, cancellationToken);
            await AddEventAsync(
                _registrationRepeated, existing, account.WorkspaceId, new UserRegistrationRepeatedV1(existing),
                transaction, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return created;
    }

    /// <summary>
    /// Not a LINQ query: EF Core translates one on its first use, and that would make the first registration with an
    /// existing address after a start visibly slower than one with a new address (TH-11).
    /// </summary>
    private static async Task<Guid> FindIdAsync(
        NewAccount account, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        var npgsql = (NpgsqlTransaction)transaction.GetDbTransaction();
        await using var command = new NpgsqlCommand(
            """
            SELECT id FROM identity.users
             WHERE workspace_id = @workspace AND email OPERATOR(extensions.=) @email::extensions.citext
            """,
            npgsql.Connection,
            npgsql);
        command.Parameters.AddWithValue("workspace", account.WorkspaceId);
        command.Parameters.AddWithValue("email", account.Email);
        return (Guid)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidOperationException("The account was deleted during the registration."));
    }

    public async Task<bool> VerifyEmailAsync(byte[] tokenHash, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow();
        var userId = await database.VerificationTokens
            .Where(token => token.TokenHash == tokenHash && token.Purpose == VerificationTokenRow.VerifyEmail
                && token.UsedAt == null && token.ExpiresAt > now)
            .Select(token => (Guid?)token.UserId)
            .SingleOrDefaultAsync(cancellationToken);
        if (userId is null)
        {
            return false;
        }

        // Decides between requests that got here at the same time: the row is locked, and only the first finds the
        // account unverified.
        var activated = await database.Users
            .Where(user => user.Id == userId && user.Status == UserStatus.Unverified)
            .ExecuteUpdateAsync(
                row => row
                    .SetProperty(user => user.Status, UserStatus.Active)
                    .SetProperty(user => user.EmailVerifiedAt, now)
                    .SetProperty(user => user.UpdatedAt, now),
                cancellationToken);
        if (activated == 0)
        {
            return false;
        }

        // Also the links of earlier e-mails.
        await database.VerificationTokens
            .Where(token => token.UserId == userId && token.Purpose == VerificationTokenRow.VerifyEmail
                && token.UsedAt == null)
            .ExecuteUpdateAsync(row => row.SetProperty(token => token.UsedAt, now), cancellationToken);
        var workspaceId = await database.Users
            .Where(user => user.Id == userId)
            .Select(user => user.WorkspaceId)
            .SingleAsync(cancellationToken);
        await AddEventAsync(
            _emailVerified, userId.Value, workspaceId, new UserEmailVerifiedV1(userId.Value), transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task RequestVerificationAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var database = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var workspaceId = await database.Users
            .Where(user => user.Id == userId && user.Status == UserStatus.Unverified)
            .Select(user => (Guid?)user.WorkspaceId)
            .SingleOrDefaultAsync(cancellationToken);
        if (workspaceId is null)
        {
            return;
        }

        await AddEventAsync(
            _verificationRequested, userId, workspaceId.Value, new UserVerificationRequestedV1(userId),
            transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
        database.VerificationTokens.Add(new VerificationTokenRow
        {
            Id = token.Id,
            UserId = token.UserId,
            Purpose = VerificationTokenRow.VerifyEmail,
            TokenHash = token.Hash,
            ExpiresAt = token.ExpiresAt,
            CreatedAt = time.GetUtcNow(),
        });
        await database.SaveChangesAsync(cancellationToken);
    }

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
