using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record VerifyEmailCommand(string? Token, string? Password, string? DisplayName, string? Username);

/// <summary>
/// Completes a registration with the link of the verification e-mail (FR-002, FR-006, flow F14). Whoever has the link owns
/// the mailbox, so they choose the password, no matter who registered the address (OQ-030). The link is used up only
/// together with everything else; after any failure it can be used again.
/// </summary>
internal sealed class VerifyEmailHandler(
    IRateLimiter limiter,
    NewPasswords newPasswords,
    IAccountStore accounts,
    IdentityMetrics metrics)
{
    private const int MaxTokenLength = 128;

    /// <summary>Null when the account is active now.</summary>
    public async Task<Failure?> HandleAsync(VerifyEmailCommand command, CancellationToken cancellationToken)
    {
        var displayName = ProfileRules.ReadDisplayName(command.DisplayName);
        if (Validate(command, displayName) is { } invalid)
        {
            return Fail("invalid", invalid);
        }

        // Before anything that is expensive or tells something, such as whether a username is taken: without a link nobody
        // gets further than this.
        var token = OneTimeToken.Hash(command.Token!);
        if (await accounts.FindUnverifiedAsync(token, cancellationToken) is not { } userId)
        {
            return Fail("invalid_link", InvalidLink());
        }

        var password = NewPasswords.Read("/password", command.Password);
        if (!password.IsSuccess)
        {
            return Fail("invalid", password.Failure);
        }

        var attempts = RateLimitKey.For(RateLimitScope.CompleteRegistrationPerUser, userId);
        var decision = await limiter.AcquireAsync([attempts], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Fail("rate_limited", Failure.RateLimited(decision.RetryAfter));
        }

        var hash = await newPasswords.HashAsync(password.Value, cancellationToken);
        if (hash.Failure is { Kind: FailureKind.Unavailable } unavailable)
        {
            // The client is told to try again, so an outage must not use up its attempts.
            await limiter.ReturnAsync(attempts, CancellationToken.None);
            return Fail("unavailable", unavailable);
        }

        if (!hash.IsSuccess)
        {
            return Fail("password_rejected", hash.Failure);
        }

        var completion = await accounts.CompleteRegistrationAsync(
            token, new AccountProfile(hash.Value, displayName.Value!, command.Username!), cancellationToken);
        switch (completion)
        {
            case RegistrationCompletion.Completed:
                metrics.CountVerification("completed");
                return null;
            case RegistrationCompletion.UsernameTaken:
                return Fail("username_taken", ProfileRules.UsernameTaken);
            default:
                return Fail("invalid_link", InvalidLink());
        }
    }

    private Failure Fail(string result, Failure failure)
    {
        metrics.CountVerification(result);
        return failure;
    }

    private static Failure InvalidLink() =>
        new(FailureKind.Gone, "email_verification.invalid_link", "The link has expired or was already used.");

    private static Failure? Validate(VerifyEmailCommand command, Result<string> displayName)
    {
        if (string.IsNullOrEmpty(command.Token))
        {
            return Failure.Required("/token");
        }

        if (command.Token.Length > MaxTokenLength)
        {
            return Failure.Invalid("/token", "too_long", $"At most {MaxTokenLength} characters are allowed.");
        }

        if (command.Password is null)
        {
            return Failure.Required("/password");
        }

        return displayName.Failure ?? ProfileRules.CheckUsername(command.Username);
    }
}
