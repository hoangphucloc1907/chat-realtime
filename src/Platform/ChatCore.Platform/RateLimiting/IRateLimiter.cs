using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ChatCore.Platform.RateLimiting;

/// <summary>The limits that exist so far, most of them from BR-025. The names are the ones in RateLimits__{name}.</summary>
public enum RateLimitScope
{
    SendPerUser,
    SendPerConversation,
    CreateGroupPerUser,
    SyncPerUser,
    SignInPerAccount,
    SignInPerAccountDaily,
    SignInPerAccountFromAnywhere,
    SignInPerAddress,
    RegisterPerAddress,
    CheckVerificationLinkPerAddress,
    CheckPasswordResetLinkPerAddress,
    VerificationEmailPerUser,
    CompleteRegistrationPerUser,
    RegistrationNoticePerUser,
    ChangeUsernamePerUser,
    UpdateProfilePerUser,
    RealtimeTicketPerSession,
    ManageSessionsPerSession,
    LookupUserPerUser,
    CreateDirectPerUser,
    CheckPeoplePerUser,
    ForgotPasswordPerAddress,
    PasswordResetEmailPerUser,
    ResetPasswordPerUser,
    ChangePasswordPerUser,
    WrongPasswordPerUser,
    UploadPerUser,
    FileLinksPerUser,
    PushSubscriptionPerUser,
    ConversationSettingsPerUser,
}

/// <summary>One bucket: a limit and whom it is counted for.</summary>
public sealed record RateLimitKey
{
    private RateLimitKey(RateLimitScope scope, string id) => (Scope, Id) = (scope, id);

    public RateLimitScope Scope { get; }

    public string Id { get; }

    public static RateLimitKey For(RateLimitScope scope, Guid id) => new(scope, id.ToString());

    /// <summary>
    /// For what somebody typed as their account, whether it exists or not. Hashed, because it is usually an e-mail
    /// address, and those do not belong in the names of keys (NFR-030).
    /// </summary>
    public static RateLimitKey ForAccount(RateLimitScope scope, string login)
    {
        ArgumentNullException.ThrowIfNull(login);
        // Lower-cased like the citext columns, or every spelling would have a limit of its own.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(login.Trim().ToLowerInvariant()));
        return new RateLimitKey(scope, Convert.ToHexStringLower(hash.AsSpan(0, 16)));
    }

    /// <summary>
    /// The same, counted apart for everyone who tries: by their device if it is known to the account, otherwise by address.
    /// </summary>
    public static RateLimitKey ForAccount(RateLimitScope scope, string login, IPAddress? address, Guid? knownDevice) =>
        new(scope, $"{ForAccount(scope, login).Id}:{knownDevice?.ToString() ?? ForAddress(scope, address).Id}");

    /// <summary>
    /// An IPv6 client usually has a whole /64 network to choose addresses from, so all of them count as one client.
    /// Requests without an address share one bucket.
    /// </summary>
    public static RateLimitKey ForAddress(RateLimitScope scope, IPAddress? address)
    {
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        return new RateLimitKey(scope, address switch
        {
            null => "unknown",
            { AddressFamily: AddressFamily.InterNetworkV6 } =>
                Convert.ToHexStringLower(address.GetAddressBytes().AsSpan(0, 8)),
            _ => address.ToString(),
        });
    }
}

/// <summary>
/// <paramref name="RejectedBy"/> is null when the request may go on; otherwise the client should wait for
/// <paramref name="RetryAfter"/>.
/// </summary>
public readonly record struct RateLimitDecision(RateLimitScope? RejectedBy, TimeSpan RetryAfter)
{
    public bool IsAllowed => RejectedBy is null;
}

/// <summary>
/// Port RateLimiter (extensibility §1): token buckets shared by all processes. A bucket holds as many tokens as the
/// limit allows per period and refills evenly.
/// </summary>
public interface IRateLimiter
{
    /// <summary>
    /// Takes one token from every bucket, or none at all when one of them is empty: a rejected request uses nothing up.
    /// Never throws because of a dependency: without Valkey, every process limits on its own (OQ-019).
    /// </summary>
    ValueTask<RateLimitDecision> AcquireAsync(
        IReadOnlyList<RateLimitKey> keys, CancellationToken cancellationToken);

    /// <summary>Gives a token back, when the request it was taken for did not happen.</summary>
    ValueTask ReturnAsync(RateLimitKey key, CancellationToken cancellationToken);
}
