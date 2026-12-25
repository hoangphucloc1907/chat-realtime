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

/// <summary>EVT-034: somebody tried to register with the e-mail address of this account.</summary>
public sealed record UserRegistrationRepeatedV1(Guid UserId)
{
    public const string EventType = "chatcore.identity.user.registration_repeated.v1";
}

/// <summary>EVT-035: the user asked for another verification e-mail.</summary>
public sealed record UserVerificationRequestedV1(Guid UserId)
{
    public const string EventType = "chatcore.identity.user.verification_requested.v1";
}
