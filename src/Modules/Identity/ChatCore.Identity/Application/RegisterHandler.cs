using System.Net;
using System.Text;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record RegisterCommand(
    string? Email, string? Password, string? DisplayName, string? Locale, IPAddress? Address);

/// <summary>
/// Registration (FR-001, flow F14). Neither the answer nor the time it takes may show whether the address already has an
/// account (TH-11): everything that is slow or can fail happens before the store finds out, and what follows from the
/// difference, the e-mail, is sent by the worker.
/// </summary>
internal sealed class RegisterHandler(
    IFeatureFlags flags,
    IRateLimiter limiter,
    IBreachedPasswordCheck breaches,
    IPasswordHasher hasher,
    IAccountStore accounts,
    IdentityMetrics metrics,
    TimeProvider time)
{
    public const string Flag = "accounts.registration";
    private const int MaxDisplayNameLength = 64;

    /// <summary>Null when the registration was accepted, which says nothing about whether an account was created.</summary>
    public async Task<Failure?> HandleAsync(RegisterCommand command, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        if (Validate(command) is { } invalid)
        {
            metrics.CountRegistration("invalid");
            return invalid;
        }

        if (PasswordPolicy.Normalize(command.Password!) is not { } password)
        {
            metrics.CountRegistration("invalid");
            return Failure.Invalid("/password", "invalid_format", "The password contains something that is not a character.");
        }

        // Before the hash, which is expensive by design, and before the call to another service.
        var address = RateLimitKey.ForAddress(RateLimitScope.RegisterPerAddress, command.Address);
        var decision = await limiter.AcquireAsync([address], cancellationToken);
        if (!decision.IsAllowed)
        {
            metrics.CountRegistration("rate_limited");
            return Failure.RateLimited(decision.RetryAfter);
        }

        if (await CheckPasswordAsync(password, cancellationToken) is { } rejected)
        {
            if (rejected.Kind is not FailureKind.Unavailable)
            {
                metrics.CountRegistration("password_rejected");
                return rejected;
            }

            // The client is told to try again, so an outage must not use up its registrations.
            await limiter.ReturnAsync(address, CancellationToken.None);
            metrics.CountRegistration("unavailable");
            return rejected;
        }

        var created = await accounts.RegisterAsync(
            new NewAccount(
                UuidV7.Create(time),
                DefaultWorkspace.Id,
                command.Email!,
                hasher.Hash(password),
                command.DisplayName!,
                command.Locale!),
            cancellationToken);
        metrics.CountRegistration(created ? "created" : "existing");
        return null;
    }

    private static Failure? Validate(RegisterCommand command)
    {
        if (command.Email is null)
        {
            return Required("/email");
        }

        if (!EmailAddress.IsValid(command.Email))
        {
            return Failure.Invalid("/email", "invalid_format", "This is not an e-mail address.");
        }

        if (command.Password is null)
        {
            return Required("/password");
        }

        if (string.IsNullOrWhiteSpace(command.DisplayName))
        {
            return Required("/display_name");
        }

        if (command.DisplayName.EnumerateRunes().Count() > MaxDisplayNameLength)
        {
            return Failure.Invalid("/display_name", "too_long", $"At most {MaxDisplayNameLength} characters are allowed.");
        }

        if (command.DisplayName.EnumerateRunes().Any(Rune.IsControl))
        {
            return Failure.Invalid("/display_name", "invalid_format", "Control characters are not allowed.");
        }

        return command.Locale switch
        {
            null => Required("/locale"),
            "vi" or "en" => null,
            _ => Failure.Invalid("/locale", "unsupported", "The languages are vi and en."),
        };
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

    private static Failure Required(string field) => Failure.Invalid(field, "required", "The field is required.");
}
