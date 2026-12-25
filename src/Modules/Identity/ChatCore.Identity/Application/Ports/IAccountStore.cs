using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Application.Ports;

/// <summary>All that is known before the owner of the address has opened the link (OQ-030).</summary>
internal sealed record NewAccount(Guid UserId, Guid WorkspaceId, string Email, string Locale);

/// <summary>What the owner of the address sets after opening the link.</summary>
internal sealed record AccountProfile(string PasswordHash, string DisplayName, string Username);

internal enum RegistrationCompletion
{
    Completed,

    /// <summary>Unknown, expired or used.</summary>
    InvalidToken,

    /// <summary>By somebody else, or held for its previous owner (BR-001).</summary>
    UsernameTaken,
}

internal sealed record NewVerificationToken(Guid Id, Guid UserId, byte[] Hash, DateTimeOffset ExpiresAt);

/// <summary>To whom an e-mail about an account goes.</summary>
internal sealed record EmailRecipient(string Email, string Locale, UserStatus Status);

internal interface IAccountStore
{
    /// <summary>
    /// Creates an unverified account, or leaves the existing one with this address as it is; false in the second case.
    /// Both do the same amount of work and announce it with an event (FR-001).
    /// </summary>
    Task<bool> RegisterAsync(NewAccount account, CancellationToken cancellationToken);

    /// <summary>The account that a valid token belongs to; null when the token is unknown, expired or used.</summary>
    Task<Guid?> FindUnverifiedAsync(byte[] tokenHash, CancellationToken cancellationToken);

    /// <summary>
    /// Sets password and names, activates the account and uses its tokens up, or changes nothing. Of several requests with
    /// the same token only one succeeds (SEC-041).
    /// </summary>
    Task<RegistrationCompletion> CompleteRegistrationAsync(
        byte[] tokenHash, AccountProfile profile, CancellationToken cancellationToken);

    /// <summary>Null when the account no longer exists or has no address.</summary>
    Task<EmailRecipient?> FindRecipientAsync(Guid userId, CancellationToken cancellationToken);

    Task AddVerificationTokenAsync(NewVerificationToken token, CancellationToken cancellationToken);

    /// <summary>
    /// Announces that somebody has forgotten the password of the account with this address. Does the same work and
    /// announces something also when there is no such account (TH-11).
    /// </summary>
    Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the token for a password reset. False, and nothing is stored, when the account is not active or got another
    /// password after the request.
    /// </summary>
    Task<bool> AddPasswordResetTokenAsync(
        NewVerificationToken token, DateTimeOffset requestedAt, CancellationToken cancellationToken);

    /// <summary>Uses up the tokens for a reset that the account got before this one.</summary>
    Task UseUpEarlierResetTokensAsync(Guid tokenId, CancellationToken cancellationToken);
}
