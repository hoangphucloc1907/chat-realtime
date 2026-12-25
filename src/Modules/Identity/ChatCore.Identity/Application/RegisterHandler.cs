using System.Net;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record RegisterCommand(string? Email, string? Locale, IPAddress? Address);

/// <summary>
/// Registration, and asking for another link by entering the address again (FR-001, FR-002, flow F14). Neither the answer
/// nor the time it takes may show whether the address already has an account (TH-11): the store does the same work in every
/// case, and what follows from the difference, the e-mail and its limit, is up to the worker.
/// </summary>
internal sealed class RegisterHandler(
    IFeatureFlags flags, IRateLimiter limiter, IAccountStore accounts, IdentityMetrics metrics, TimeProvider time)
{
    public const string Flag = "accounts.registration";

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

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.ForAddress(RateLimitScope.RegisterPerAddress, command.Address)], cancellationToken);
        if (!decision.IsAllowed)
        {
            metrics.CountRegistration("rate_limited");
            return Failure.RateLimited(decision.RetryAfter);
        }

        var created = await accounts.RegisterAsync(
            new NewAccount(UuidV7.Create(time), DefaultWorkspace.Id, command.Email!, command.Locale!), cancellationToken);
        metrics.CountRegistration(created ? "created" : "existing");
        return null;
    }

    private static Failure? Validate(RegisterCommand command)
    {
        if (command.Email is null)
        {
            return Failure.Required("/email");
        }

        if (!EmailAddress.IsValid(command.Email))
        {
            return Failure.Invalid("/email", "invalid_format", "This is not an e-mail address.");
        }

        return command.Locale switch
        {
            null => Failure.Required("/locale"),
            "vi" or "en" => null,
            _ => Failure.Invalid("/locale", "unsupported", "The languages are vi and en."),
        };
    }
}
