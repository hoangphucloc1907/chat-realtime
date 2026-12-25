using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Application.Ports;

internal sealed record NewAccount(
    Guid UserId, Guid WorkspaceId, string Email, string PasswordHash, string DisplayName, string Locale);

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

    /// <summary>
    /// Uses the token up and activates its account. False when it is unknown, expired or used; of several requests with
    /// the same token only one succeeds (SEC-041).
    /// </summary>
    Task<bool> VerifyEmailAsync(byte[] tokenHash, CancellationToken cancellationToken);

    /// <summary>Announces that the user wants another verification e-mail; nothing happens if none is needed.</summary>
    Task RequestVerificationAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Null when the account no longer exists or has no address.</summary>
    Task<EmailRecipient?> FindRecipientAsync(Guid userId, CancellationToken cancellationToken);

    Task AddVerificationTokenAsync(NewVerificationToken token, CancellationToken cancellationToken);
}
