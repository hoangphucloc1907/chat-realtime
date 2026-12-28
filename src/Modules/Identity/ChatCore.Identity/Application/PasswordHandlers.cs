using System.Net;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>
/// Asking for a link to reset a forgotten password (FR-005, flow F15). As for the registration, neither the answer nor the
/// time it takes may show whether the address has an account (TH-11): the store does the same work in every case. Whether
/// an e-mail is sent, and its limit per account, is up to the worker.
/// </summary>
internal sealed class ForgotPasswordHandler(
    IFeatureFlags flags, IRateLimiter limiter, IAccountStore accounts, IdentityMetrics metrics)
{
    public const string Flag = "accounts.password_reset";
    private const string Action = "forgot";

    /// <summary>Null when the request was accepted, which says nothing about whether an e-mail follows.</summary>
    public async Task<Failure?> HandleAsync(string? email, IPAddress? address, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        if (email is null || !EmailAddress.IsValid(email))
        {
            metrics.CountPassword(Action, "invalid");
            return email is null
                ? Failure.Required("/email")
                : Failure.Invalid("/email", "invalid_format", "This is not an e-mail address.");
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.ForAddress(RateLimitScope.ForgotPasswordPerAddress, address)], cancellationToken);
        if (!decision.IsAllowed)
        {
            metrics.CountPassword(Action, "rate_limited");
            return Failure.RateLimited(decision.RetryAfter);
        }

        await accounts.RequestPasswordResetAsync(email, cancellationToken);
        metrics.CountPassword(Action, "accepted");
        return null;
    }
}

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record ResetPasswordCommand(
    string? Token, string? NewPassword, bool HasDevice, Guid? DeviceId, string? DeviceName, RequestOrigin Origin);

/// <param name="DeviceId">Known to the account from now on; null when the client did not name a device.</param>
internal sealed record PasswordResetView(Guid? DeviceId);

/// <summary>
/// Sets a new password with the link of the e-mail (FR-005, SEC-041). The link is used up only together with everything
/// else; after any failure it can be used again.
/// </summary>
internal sealed class ResetPasswordHandler(
    IRateLimiter limiter,
    NewPasswords newPasswords,
    IPasswordStore store,
    IRevokedSessions revoked,
    IdentityMetrics metrics,
    TimeProvider time)
{
    private const int MaxTokenLength = 128;

    public async Task<Result<PasswordResetView>> HandleAsync(
        ResetPasswordCommand command, CancellationToken cancellationToken)
    {
        var password = NewPasswords.Read("/new_password", command.NewPassword);
        if (Validate(command, password) is { } invalid)
        {
            return Fail("invalid", invalid);
        }

        // Before anything that is expensive: without a link nobody gets further than this.
        var token = OneTimeToken.Hash(command.Token!);
        if (await store.FindResetAsync(token, cancellationToken) is not { } userId)
        {
            return Fail("invalid_link", InvalidLink());
        }

        var attempts = RateLimitKey.For(RateLimitScope.ResetPasswordPerUser, userId);
        var decision = await limiter.AcquireAsync([attempts], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Fail("rate_limited", Failure.RateLimited(decision.RetryAfter));
        }

        var hash = await newPasswords.HashAsync(password.Value!, cancellationToken);
        if (hash.Failure is { Kind: FailureKind.Unavailable } unavailable)
        {
            await limiter.ReturnAsync(attempts, CancellationToken.None);
            return Fail("unavailable", unavailable);
        }

        if (!hash.IsSuccess)
        {
            return Fail("password_rejected", hash.Failure);
        }

        var device = command.HasDevice ? new DeviceClaim(command.DeviceId, UuidV7.Create(time), command.DeviceName!) : null;
        if (await store.ResetAsync(userId, new PasswordReset(token, hash.Value, device, command.Origin), cancellationToken)
            is not { } outcome)
        {
            // Another request with this token was faster, or a newer link has replaced it.
            return Fail("invalid_link", InvalidLink());
        }

        // Committed, so it no longer depends on the client waiting for the answer.
        await revoked.AddAsync([.. outcome.Ended.Select(ended => ended.SessionId)], CancellationToken.None);
        metrics.CountPassword("reset", "completed");
        return new PasswordResetView(outcome.DeviceId);
    }

    public static Failure? CheckToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return Failure.Required("/token");
        }

        return token.Length > MaxTokenLength
            ? Failure.Invalid("/token", "too_long", $"At most {MaxTokenLength} characters are allowed.")
            : null;
    }

    private static Failure? Validate(ResetPasswordCommand command, Result<string> password) =>
        CheckToken(command.Token)
        ?? password.Failure
        ?? (command.HasDevice ? DeviceName.Check(command.DeviceName) : null);

    public static Failure InvalidLink() =>
        new(FailureKind.Gone, "password_reset.invalid_link", "The link has expired or was already used.");

    private Failure Fail(string result, Failure failure)
    {
        metrics.CountPassword("reset", result);
        return failure;
    }
}

/// <summary>
/// Tells whether the link of a reset e-mail can still be used, without using it up (FR-005, OQ-037), so that nobody types
/// a new password for nothing. The same rules as for <see cref="CheckVerificationLinkHandler"/>.
/// </summary>
internal sealed class CheckPasswordResetLinkHandler(IRateLimiter limiter, IPasswordStore store)
{
    /// <summary>Null when the link can be used now.</summary>
    public async Task<Failure?> HandleAsync(string? token, IPAddress? address, CancellationToken cancellationToken)
    {
        if (ResetPasswordHandler.CheckToken(token) is { } invalid)
        {
            return invalid;
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.ForAddress(RateLimitScope.CheckPasswordResetLinkPerAddress, address)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        return await store.FindResetAsync(OneTimeToken.Hash(token!), cancellationToken) is null
            ? ResetPasswordHandler.InvalidLink()
            : null;
    }
}

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record ChangePasswordCommand(
    Guid UserId,
    Guid SessionId,
    string? CurrentPassword,
    string? NewPassword,
    bool RevokeOtherSessions,
    RequestOrigin Origin);

/// <summary>Changing the password while signed in (FR-009). The access token alone is not enough: it may be stolen.</summary>
internal sealed class ChangePasswordHandler(
    IFeatureFlags flags,
    IRateLimiter limiter,
    PasswordWork passwords,
    NewPasswords newPasswords,
    IPasswordStore store,
    IRevokedSessions revoked,
    IdentityMetrics metrics)
{
    public const string Flag = "accounts.password_change";

    /// <summary>Null when the password has changed.</summary>
    public async Task<Failure?> HandleAsync(ChangePasswordCommand command, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        var current = NewPasswords.Read("/current_password", command.CurrentPassword);
        var next = NewPasswords.Read("/new_password", command.NewPassword);
        if ((current.Failure ?? next.Failure) is { } invalid)
        {
            return Fail("invalid", invalid);
        }

        if (PasswordPolicy.Check(current.Value!) is PasswordProblem.TooLong)
        {
            return Fail("invalid", Failure.Invalid(
                "/current_password", "too_long", $"At most {PasswordPolicy.MaxLength} characters are allowed."));
        }

        // Both are taken before the check, so that many guesses at once do not get around the limit. The one for wrong
        // passwords is given back when the password is right.
        var attempts = RateLimitKey.For(RateLimitScope.ChangePasswordPerUser, command.UserId);
        var guesses = RateLimitKey.For(RateLimitScope.WrongPasswordPerUser, command.UserId);
        var decision = await limiter.AcquireAsync([attempts, guesses], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Fail("rate_limited", Failure.RateLimited(decision.RetryAfter));
        }

        var verified = await store.FindHashAsync(command.UserId, cancellationToken);
        var isRight = await passwords.VerifyAsync(current.Value!, verified, cancellationToken);
        if (isRight is false)
        {
            // Also when the client has gone: nobody can guess unnoticed by not waiting for the answer.
            await store.RecordWrongPasswordAsync(
                command.UserId, command.SessionId, command.Origin, CancellationToken.None);
            return Fail("wrong_password", WrongPassword());
        }

        await limiter.ReturnAsync(guesses, CancellationToken.None);
        if (isRight is null)
        {
            await limiter.ReturnAsync(attempts, CancellationToken.None);
            return Fail("unavailable", new Failure(
                FailureKind.Unavailable, "auth.busy", "Too many people are signing in at the moment."));
        }

        var hash = await newPasswords.HashAsync(next.Value!, cancellationToken);
        if (hash.Failure is { Kind: FailureKind.Unavailable } unavailable)
        {
            await limiter.ReturnAsync(attempts, CancellationToken.None);
            return Fail("unavailable", unavailable);
        }

        if (!hash.IsSuccess)
        {
            return Fail("password_rejected", hash.Failure);
        }

        var ended = await store.ChangeAsync(
            new PasswordChange(
                command.UserId, command.SessionId, verified!, hash.Value, command.RevokeOtherSessions, command.Origin),
            cancellationToken);
        if (ended is null)
        {
            // It changed, or the session ended, since the check. No audit entry: the password was right then.
            return Fail("wrong_password", WrongPassword());
        }

        // Committed, so it no longer depends on the client waiting for the answer.
        await revoked.AddAsync([.. ended.Select(session => session.SessionId)], CancellationToken.None);
        metrics.CountPassword("change", "completed");
        return null;
    }

    private static Failure WrongPassword() =>
        new(FailureKind.Unauthenticated, "auth.invalid_credentials", "The current password is wrong.");

    private Failure Fail(string result, Failure failure)
    {
        metrics.CountPassword("change", result);
        return failure;
    }
}
