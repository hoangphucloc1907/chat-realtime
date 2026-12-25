using System.Text;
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
    IBreachedPasswordCheck breaches,
    PasswordWork passwords,
    IAccountStore accounts,
    IdentityMetrics metrics)
{
    private const int MaxTokenLength = 128;
    private const int MaxDisplayNameLength = 64;

    /// <summary>Null when the account is active now.</summary>
    public async Task<Failure?> HandleAsync(VerifyEmailCommand command, CancellationToken cancellationToken)
    {
        if (Validate(command) is { } invalid)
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

        if (PasswordPolicy.Normalize(command.Password!) is not { } password)
        {
            return Fail("invalid", Failure.Invalid(
                "/password", "invalid_format", "The password contains something that is not a character."));
        }

        var attempts = RateLimitKey.For(RateLimitScope.CompleteRegistrationPerUser, userId);
        var decision = await limiter.AcquireAsync([attempts], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Fail("rate_limited", Failure.RateLimited(decision.RetryAfter));
        }

        if (await CheckPasswordAsync(password, cancellationToken) is { } rejected)
        {
            if (rejected.Kind is not FailureKind.Unavailable)
            {
                return Fail("password_rejected", rejected);
            }

            // The client is told to try again, so an outage must not use up its attempts.
            await limiter.ReturnAsync(attempts, CancellationToken.None);
            return Fail("unavailable", rejected);
        }

        if (await passwords.HashAsync(password, cancellationToken) is not { } hash)
        {
            await limiter.ReturnAsync(attempts, CancellationToken.None);
            return Fail("unavailable", new Failure(
                FailureKind.Unavailable, "auth.busy", "Too many people are signing in at the moment."));
        }

        var completion = await accounts.CompleteRegistrationAsync(
            token, new AccountProfile(hash, command.DisplayName!, command.Username!), cancellationToken);
        switch (completion)
        {
            case RegistrationCompletion.Completed:
                metrics.CountVerification("completed");
                return null;
            case RegistrationCompletion.UsernameTaken:
                return Fail("username_taken", new Failure(
                    FailureKind.Conflict, "username.taken", "Somebody else has this username. Choose another one."));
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

    private static Failure? Validate(VerifyEmailCommand command)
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

        if (string.IsNullOrWhiteSpace(command.DisplayName))
        {
            return Failure.Required("/display_name");
        }

        if (command.DisplayName.EnumerateRunes().Count() > MaxDisplayNameLength)
        {
            return Failure.Invalid("/display_name", "too_long", $"At most {MaxDisplayNameLength} characters are allowed.");
        }

        if (command.DisplayName.EnumerateRunes().Any(Rune.IsControl))
        {
            return Failure.Invalid("/display_name", "invalid_format", "Control characters are not allowed.");
        }

        if (command.Username is null)
        {
            return Failure.Required("/username");
        }

        return Username.IsValid(command.Username)
            ? null
            : Failure.Invalid(
                "/username",
                "invalid_format",
                "Use 3 to 32 characters: a to z, digits, _ and ., but no . at the beginning or the end.");
    }

    private async Task<Failure?> CheckPasswordAsync(string password, CancellationToken cancellationToken)
    {
        switch (PasswordPolicy.Check(password))
        {
            case PasswordProblem.TooShort:
                return Rejected("password.too_short", $"Use at least {PasswordPolicy.MinLength} characters.");
            case PasswordProblem.TooLong:
                return Rejected("password.too_long", $"Use at most {PasswordPolicy.MaxLength} characters.");
            default:
                break;
        }

        return await breaches.CheckAsync(password, cancellationToken) switch
        {
            BreachCheck.NotFound => null,
            BreachCheck.Breached => Rejected(
                "password.breached", "This password appears in a known data breach. Choose another one."),
            _ => new Failure(
                FailureKind.Unavailable, "password.check_unavailable", "The password cannot be checked at the moment."),
        };
    }

    private static Failure Rejected(string code, string detail) => new(FailureKind.RuleViolation, code, detail);
}
