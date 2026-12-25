using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;

namespace ChatCore.Identity.Application.Ports;

/// <summary>What sign-in needs to know about the account with the address that was entered.</summary>
/// <param name="UserId">The account.</param>
/// <param name="Status">Only an active account may sign in (INV-02).</param>
/// <param name="PasswordHash">Null until the registration is completed.</param>
/// <param name="IsKnownDevice">Whether the device of the request has signed in to this account before.</param>
internal sealed record SignInAccount(Guid UserId, UserStatus Status, string? PasswordHash, bool IsKnownDevice);

/// <summary>A sign-in whose password was right.</summary>
/// <param name="UserId">The account.</param>
/// <param name="VerifiedHash">The hash that the password matched; if it is another one by now, the sign-in fails.</param>
/// <param name="SessionId">The ID of the new session.</param>
/// <param name="DeviceId">What the client sent as its device; counts only if it belongs to the account.</param>
/// <param name="NewDeviceId">The ID of the device otherwise.</param>
/// <param name="DeviceName">Shown in the list of sessions.</param>
/// <param name="Token">The first refresh token.</param>
/// <param name="Origin">Where the request came from.</param>
internal sealed record NewSession(
    Guid UserId,
    string VerifiedHash,
    Guid SessionId,
    Guid? DeviceId,
    Guid NewDeviceId,
    string DeviceName,
    RefreshToken Token,
    RequestOrigin Origin);

/// <summary>The account as its owner sees it.</summary>
internal sealed record OwnAccount(
    Guid UserId,
    Guid WorkspaceId,
    UserStatus Status,
    string? Email,
    bool IsEmailVerified,
    string? Username,
    string DisplayName,
    Guid? AvatarAttachmentId,
    string Locale,
    bool IsPresenceHidden,
    bool IsPushPreviewEnabled,
    bool IsAdministrator,
    bool IsMfaEnabled);

/// <summary>A session that may get an access token, with the refresh token for the client.</summary>
/// <param name="SessionId">The session.</param>
/// <param name="DeviceId">Its device.</param>
/// <param name="Account">Its owner.</param>
/// <param name="AuthenticationMethods">How the owner signed in, for the claim amr.</param>
/// <param name="Token">The refresh token that the client has to store; null when it already has the current one.</param>
/// <param name="TokenLifetime">How long the token can be used if nothing happens.</param>
internal sealed record ActiveSession(
    Guid SessionId,
    Guid DeviceId,
    OwnAccount Account,
    IReadOnlyList<string> AuthenticationMethods,
    RefreshToken? Token,
    TimeSpan TokenLifetime);

/// <summary>A session that this call ended.</summary>
internal sealed record EndedSession(Guid SessionId, SessionRevocation Reason);

/// <summary>
/// Session is null when the client has to sign in (again): for a sign-in because the account changed since the password
/// was checked, for a refresh because the token is worth nothing.
/// </summary>
internal sealed record SessionOutcome(ActiveSession? Session, IReadOnlyList<EndedSession> Ended);

/// <summary>Sessions, devices, and the audit entries and events that belong to them, each in one transaction.</summary>
internal interface ISessionStore
{
    /// <summary>The same single query whether or not the account exists (TH-11); null when it does not.</summary>
    Task<SignInAccount?> FindForSignInAsync(string email, Guid? device, CancellationToken cancellationToken);

    /// <summary>Writes the audit entry; user is null when no account belongs to the address.</summary>
    Task RecordFailureAsync(
        Guid? user, SignInFailure failure, RequestOrigin origin, CancellationToken cancellationToken);

    /// <summary>
    /// Creates the session and ends the ones it replaces: that of the same device, and the oldest beyond 20 (BR-026).
    /// </summary>
    Task<SessionOutcome> SignInAsync(NewSession session, CancellationToken cancellationToken);

    /// <summary>Applies <see cref="RefreshRotation"/>. Requests for one session happen one after the other.</summary>
    Task<SessionOutcome> RefreshAsync(
        RefreshToken token, RequestOrigin origin, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the session of the access token and the one of the refresh token, if they are still active.
    /// </summary>
    Task<IReadOnlyList<EndedSession>> SignOutAsync(
        Guid? session, RefreshToken? token, RequestOrigin origin, CancellationToken cancellationToken);
}
