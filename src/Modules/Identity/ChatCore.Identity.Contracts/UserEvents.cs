namespace ChatCore.Identity.Contracts;

/// <summary>EVT-001: an account was created; its e-mail address is not verified yet.</summary>
public sealed record UserRegisteredV1(Guid UserId, string Locale)
{
    public const string EventType = "chatcore.identity.user.registered.v1";
}

/// <summary>EVT-002</summary>
public sealed record UserEmailVerifiedV1(Guid UserId)
{
    public const string EventType = "chatcore.identity.user.email_verified.v1";
}

/// <summary>
/// EVT-003: something that others see or that decides what they see has changed: display_name, username, avatar or
/// presence_hidden. Only the names of the fields; whoever needs the values reads them.
/// </summary>
public sealed record UserProfileUpdatedV1(Guid UserId, IReadOnlyList<string> Changed)
{
    public const string EventType = "chatcore.identity.user.profile_updated.v1";
}

/// <summary>EVT-004: a session ended before its time. The reason is one of <c>sessions.revoke_reason</c>.</summary>
public sealed record SessionRevokedV1(Guid UserId, Guid SessionId, Guid DeviceId, string Reason)
{
    public const string EventType = "chatcore.identity.session.revoked.v1";
}

/// <summary>
/// EVT-034: somebody entered the e-mail address of this account to register. If it is not verified yet, that is how another
/// link is requested.
/// </summary>
public sealed record UserRegistrationRepeatedV1(Guid UserId)
{
    public const string EventType = "chatcore.identity.user.registration_repeated.v1";
}

/// <summary>
/// EVT-036: somebody entered an e-mail address to reset a forgotten password. Null when no account has the address: the
/// event is written anyway, so that the time of the answer does not show the difference.
/// </summary>
public sealed record UserPasswordResetRequestedV1(Guid? UserId)
{
    public const string EventType = "chatcore.identity.user.password_reset_requested.v1";
}

/// <summary>EVT-037: the account has another password, after a reset or a change.</summary>
public sealed record UserPasswordChangedV1(Guid UserId)
{
    public const string EventType = "chatcore.identity.user.password_changed.v1";
}

/// <summary>EVT-035: the user asked for another verification e-mail. Not written any more since STORY-0109.</summary>
public sealed record UserVerificationRequestedV1(Guid UserId)
{
    public const string EventType = "chatcore.identity.user.verification_requested.v1";
}
