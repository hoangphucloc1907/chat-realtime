using ChatCore.Platform.Audit;

namespace ChatCore.Identity.Domain;

internal enum SignInFailure
{
    UnknownAccount,
    WrongPassword,
    WrongCode,
    AccountLocked,
    AccountUnverified,

    /// <summary>The owner has asked for its deletion.</summary>
    AccountClosed,
}

/// <summary>The reasons of <c>sessions.revoke_reason</c> that come from an action (data-model §2.1).</summary>
internal enum SessionRevocation
{
    Logout,
    RemoteLogout,
    PasswordChanged,
    ReuseDetected,
    AccountLocked,
    AccountDeleted,

    /// <summary>BR-026: one session per device, and at most 20 per user.</summary>
    LimitExceeded,
}

/// <summary>
/// The audit entries of sign-in, password and session (FR-095). The use cases write them in their transactions; the
/// session list comes with a later story of EP-01.
/// </summary>
internal static class IdentityAudit
{
    private const string User = "user";
    private const string Session = "session";

    public static AuditEntry SignInSucceeded(
        Guid workspace, Guid user, Guid session, Guid device, RequestOrigin origin) => new(
            workspace, ActorType.User, user, "auth.login.succeeded", Session, session, origin,
            new AuditDetails().AddId("device_id", device));

    /// <param name="workspace">The workspace.</param>
    /// <param name="user">
    /// The account that was tried; it is the target, not the actor, because nobody has proved to be its owner. Null when no
    /// account belongs to what was entered. The input itself is never recorded.
    /// </param>
    /// <param name="failure">Why it failed; the client only learns that it did.</param>
    /// <param name="origin">Where the attempt came from.</param>
    public static AuditEntry SignInFailed(
        Guid workspace, Guid? user, SignInFailure failure, RequestOrigin origin) => new(
            workspace, ActorType.User, ActorId: null, "auth.login.failed", User, user, origin,
            new AuditDetails().AddCode("reason", failure));

    /// <summary>By the signed-in user, who entered the current password.</summary>
    public static AuditEntry PasswordChanged(Guid workspace, Guid user, RequestOrigin origin) =>
        new(workspace, ActorType.User, user, "auth.password.changed", User, user, origin);

    /// <summary>
    /// Somebody in a session of the account entered a wrong current password. The account is the target, not the actor:
    /// the session may be stolen. The input itself is never recorded.
    /// </summary>
    public static AuditEntry PasswordChangeFailed(Guid workspace, Guid user, Guid session, RequestOrigin origin) => new(
        workspace, ActorType.User, ActorId: null, "auth.password.change_failed", User, user, origin,
        new AuditDetails().AddId("session_id", session));

    /// <summary>With the link from an e-mail.</summary>
    public static AuditEntry PasswordReset(Guid workspace, Guid user, RequestOrigin origin) =>
        new(workspace, ActorType.User, user, "auth.password.reset", User, user, origin);

    /// <summary>
    /// The owner's session ended. The owner is the actor only for the reasons that are an action of the owner; a session
    /// is also ended by an administrator or by the system.
    /// </summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="owner">Whose session it was.</param>
    /// <param name="session">The session.</param>
    /// <param name="reason">Why it ended.</param>
    /// <param name="administrator">Who locked the account; required for that reason and only allowed there.</param>
    /// <param name="origin">Where the request came from; <see cref="RequestOrigin.None"/> without one.</param>
    public static AuditEntry SessionRevoked(
        Guid workspace,
        Guid owner,
        Guid session,
        SessionRevocation reason,
        RequestOrigin origin,
        Guid? administrator = null)
    {
        if ((reason is SessionRevocation.AccountLocked) != (administrator is not null))
        {
            throw new ArgumentException("An administrator is named if and only if the account was locked.", nameof(administrator));
        }

        var (type, actor) = reason switch
        {
            SessionRevocation.AccountLocked => (ActorType.Admin, administrator),
            // The one who used the stolen token is not known; the limit and the deletion are applied by a job.
            SessionRevocation.ReuseDetected or SessionRevocation.LimitExceeded or SessionRevocation.AccountDeleted =>
                (ActorType.System, (Guid?)null),
            _ => (ActorType.User, owner),
        };
        return new AuditEntry(
            workspace, type, actor, "auth.session.revoked", Session, session, origin,
            new AuditDetails().AddId("user_id", owner).AddCode("reason", reason));
    }
}
