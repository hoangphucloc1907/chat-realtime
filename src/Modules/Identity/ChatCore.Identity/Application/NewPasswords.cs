using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>BR-002, the same wherever a password is set: registration, reset and change.</summary>
internal sealed class NewPasswords(IBreachedPasswordCheck breaches, PasswordWork passwords)
{
    /// <summary>The password in the form that is checked and hashed, or why it is none.</summary>
    /// <param name="field">Where the client sent it.</param>
    /// <param name="value">What the client sent.</param>
    public static Result<string> Read(string field, string? value) =>
        value is null ? Failure.Required(field)
        : PasswordPolicy.Normalize(value) is { } password ? password
        : Failure.Invalid(field, "invalid_format", "The password contains something that is not a character.");

    /// <summary>
    /// The hash of a password that may be used. The failure is <see cref="FailureKind.Unavailable"/> when it is not the
    /// password's fault; the attempt should not count then, because the client is told to try again.
    /// </summary>
    public async Task<Result<string>> HashAsync(string password, CancellationToken cancellationToken)
    {
        if (await CheckAsync(password, cancellationToken) is { } rejected)
        {
            return rejected;
        }

        return await passwords.HashAsync(password, cancellationToken) is { } hash
            ? hash
            : new Failure(FailureKind.Unavailable, "auth.busy", "Too many people are signing in at the moment.");
    }

    private async Task<Failure?> CheckAsync(string password, CancellationToken cancellationToken)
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
