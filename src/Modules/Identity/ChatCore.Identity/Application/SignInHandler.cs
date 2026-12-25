using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Audit;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record SignInCommand(
    string? Email, string? Password, bool HasDevice, Guid? DeviceId, string? DeviceName, RequestOrigin Origin);

/// <summary>
/// Signing in (FR-003, flow F01). Whatever is wrong, the client gets the same answer after the same work: one query, one
/// password check, one audit entry (TH-11).
/// </summary>
internal sealed class SignInHandler(
    IFeatureFlags flags,
    IRateLimiter limiter,
    ISessionStore sessions,
    PasswordWork passwords,
    IAccessTokenIssuer accessTokens,
    IRevokedSessions revoked,
    IdentityMetrics metrics,
    TimeProvider time)
{
    public const string Flag = "accounts.sign_in";
    private const int MaxDeviceNameLength = 100;

    public async Task<Result<SignedIn>> HandleAsync(SignInCommand command, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        // None of this depends on the account.
        if (Validate(command) is { } invalid)
        {
            return Fail("invalid", invalid);
        }

        if (PasswordPolicy.Normalize(command.Password!) is not { } password)
        {
            return Fail("invalid", Failure.Invalid(
                "/password", "invalid_format", "The password contains something that is not a character."));
        }

        if (PasswordPolicy.Check(password) is PasswordProblem.TooLong)
        {
            return Fail("invalid", Failure.Invalid(
                "/password", "too_long", $"At most {PasswordPolicy.MaxLength} characters are allowed."));
        }

        var account = await sessions.FindForSignInAsync(command.Email!, command.DeviceId, cancellationToken);
        var limits = LimitsOf(command, account);
        var decision = await limiter.AcquireAsync(limits, cancellationToken);
        if (!decision.IsAllowed)
        {
            return Fail("rate_limited", Failure.RateLimited(decision.RetryAfter));
        }

        if (await passwords.VerifyAsync(password, account?.PasswordHash, cancellationToken) is not { } isRight)
        {
            await ReturnAsync(limits);
            return Fail("busy", new Failure(
                FailureKind.Unavailable, "auth.busy", "Too many people are signing in at the moment."));
        }

        if (Refuse(account, isRight) is { } reason)
        {
            return await FailAsync(account?.UserId, reason, command.Origin);
        }

        var outcome = await sessions.SignInAsync(
            new NewSession(
                account!.UserId,
                account.PasswordHash!,
                SessionId: UuidV7.Create(time),
                command.DeviceId,
                NewDeviceId: UuidV7.Create(time),
                command.DeviceName!,
                RefreshToken.Create(),
                command.Origin),
            cancellationToken);
        if (outcome.Session is null)
        {
            // Suspended, or the password changed, during the last milliseconds.
            return await FailAsync(account.UserId, SignInFailure.WrongPassword, command.Origin);
        }

        // Committed. Only failures count towards the limits (FR-003).
        await revoked.AddAsync([.. outcome.Ended.Select(ended => ended.SessionId)], CancellationToken.None);
        await ReturnAsync(limits);
        metrics.CountSignIn("succeeded");
        return SignedIn.From(outcome.Session, accessTokens);
    }

    /// <summary>
    /// BR-025 without a way to lock somebody out: whoever guesses uses up the limit of their own address for this account.
    /// The limit for all of them together stops guessing from many addresses; it does not count for a device that has
    /// signed in to the account before, whose ID nobody else knows, so its owner gets in even during an attack.
    /// </summary>
    private static List<RateLimitKey> LimitsOf(SignInCommand command, SignInAccount? account)
    {
        var (email, address) = (command.Email!, command.Origin.Address);
        var device = account is { IsKnownDevice: true } ? command.DeviceId : null;
        var limits = new List<RateLimitKey>
        {
            RateLimitKey.ForAddress(RateLimitScope.SignInPerAddress, address),
            RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, email, address, device),
            RateLimitKey.ForAccount(RateLimitScope.SignInPerAccountDaily, email, address, device),
        };
        if (device is null)
        {
            limits.Add(RateLimitKey.ForAccount(RateLimitScope.SignInPerAccountFromAnywhere, email));
        }

        return limits;
    }

    /// <summary>Null when the account may sign in.</summary>
    private static SignInFailure? Refuse(SignInAccount? account, bool isRight) => account switch
    {
        null => SignInFailure.UnknownAccount,
        { Status: UserStatus.Unverified } => SignInFailure.AccountUnverified,
        _ when !isRight => SignInFailure.WrongPassword,
        { Status: UserStatus.Active } => null,
        { Status: UserStatus.Locked } => SignInFailure.AccountLocked,
        _ => SignInFailure.AccountClosed,
    };

    private static Failure? Validate(SignInCommand command)
    {
        if (command.Email is null)
        {
            return Failure.Required("/email");
        }

        if (!EmailAddress.IsValid(command.Email))
        {
            return Failure.Invalid("/email", "invalid_format", "This is not an e-mail address.");
        }

        if (command.Password is null)
        {
            return Failure.Required("/password");
        }

        if (!command.HasDevice)
        {
            return Failure.Required("/device");
        }

        if (string.IsNullOrWhiteSpace(command.DeviceName))
        {
            return Failure.Required("/device/name");
        }

        if (command.DeviceName.EnumerateRunes().Count() > MaxDeviceNameLength)
        {
            return Failure.Invalid("/device/name", "too_long", $"At most {MaxDeviceNameLength} characters are allowed.");
        }

        return command.DeviceName.Any(char.IsControl)
            ? Failure.Invalid("/device/name", "invalid_format", "Control characters are not allowed.")
            : null;
    }

    private async Task<Failure> FailAsync(Guid? user, SignInFailure reason, RequestOrigin origin)
    {
        // Also when the client has gone: nobody can guess unnoticed by not waiting for the answer.
        await sessions.RecordFailureAsync(user, reason, origin, CancellationToken.None);
        return Fail("failed", new Failure(
            FailureKind.Unauthenticated, "auth.invalid_credentials", "The email or the password is wrong."));
    }

    private Failure Fail(string result, Failure failure)
    {
        metrics.CountSignIn(result);
        return failure;
    }

    private async Task ReturnAsync(List<RateLimitKey> limits)
    {
        foreach (var limit in limits)
        {
            await limiter.ReturnAsync(limit, CancellationToken.None);
        }
    }
}
