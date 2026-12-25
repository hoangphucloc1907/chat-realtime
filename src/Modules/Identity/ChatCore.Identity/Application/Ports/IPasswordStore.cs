using ChatCore.Platform.Audit;

namespace ChatCore.Identity.Application.Ports;

/// <summary>The device of a request.</summary>
/// <param name="Id">What the client sent; counts only if it belongs to the account.</param>
/// <param name="NewId">The ID of the device otherwise.</param>
/// <param name="Name">Shown in the list of sessions.</param>
internal sealed record DeviceClaim(Guid? Id, Guid NewId, string Name);

/// <param name="TokenHash">Of the token in the link.</param>
/// <param name="PasswordHash">The new password.</param>
/// <param name="Device">Counts as known to the account afterwards; null when the client did not name one.</param>
/// <param name="Origin">Where the request came from.</param>
internal sealed record PasswordReset(byte[] TokenHash, string PasswordHash, DeviceClaim? Device, RequestOrigin Origin);

/// <param name="UserId">The account.</param>
/// <param name="SessionId">The session of the request, which always goes on.</param>
/// <param name="VerifiedHash">The hash that the current password matched; if it is another one by now, nothing changes.</param>
/// <param name="PasswordHash">The new password.</param>
/// <param name="EndsOtherSessions">Whether all sessions but this one end.</param>
/// <param name="Origin">Where the request came from.</param>
internal sealed record PasswordChange(
    Guid UserId, Guid SessionId, string VerifiedHash, string PasswordHash, bool EndsOtherSessions, RequestOrigin Origin);

/// <param name="DeviceId">The device that counts as known now; null when the client did not name one.</param>
/// <param name="Ended">The sessions that ended.</param>
internal sealed record PasswordResetOutcome(Guid? DeviceId, IReadOnlyList<EndedSession> Ended);

/// <summary>
/// Replaces passwords, together with the sessions, audit entries and events that belong to it, each in one transaction that
/// locks the account first (data-model §2.1). So of several requests at the same time only one succeeds, and a sign-in
/// with the old password either finds the new one or leaves a session that is ended here.
/// </summary>
internal interface IPasswordStore
{
    /// <summary>The active account that a valid token belongs to; null when the token is unknown, expired or used.</summary>
    Task<Guid?> FindResetAsync(byte[] tokenHash, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the password, uses the token up and ends every session; null, and nothing has changed, when the token is no
    /// longer valid.
    /// </summary>
    Task<PasswordResetOutcome?> ResetAsync(Guid userId, PasswordReset reset, CancellationToken cancellationToken);

    /// <summary>The current hash of an active account.</summary>
    Task<string?> FindHashAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Writes the audit entry for a wrong current password.</summary>
    Task RecordWrongPasswordAsync(
        Guid userId, Guid sessionId, RequestOrigin origin, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the password; links for a reset that were sent before stop working. Returns the sessions that ended; null, and
    /// nothing has changed, when the password, the account or the session is no longer the one that was checked.
    /// </summary>
    Task<IReadOnlyList<EndedSession>?> ChangeAsync(PasswordChange change, CancellationToken cancellationToken);
}
