using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>Uses the link of the verification e-mail and sends it again (FR-002).</summary>
internal sealed class VerifyEmailHandler(IAccountStore accounts, IRateLimiter limiter)
{
    private const int MaxTokenLength = 128;

    /// <summary>Null when the account is active now.</summary>
    public async Task<Failure?> VerifyAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            return Failure.Invalid("/token", "required", "The field is required.");
        }

        if (token.Length > MaxTokenLength)
        {
            return Failure.Invalid("/token", "too_long", $"At most {MaxTokenLength} characters are allowed.");
        }

        return await accounts.VerifyEmailAsync(OneTimeToken.Hash(token), cancellationToken)
            ? null
            : new Failure(
                FailureKind.Gone, "email_verification.invalid_link", "The link has expired or was already used.");
    }

    /// <summary>Null when the request was accepted; nothing is sent to an address that is already verified.</summary>
    public async Task<Failure?> ResendAsync(Caller caller, CancellationToken cancellationToken)
    {
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.ResendVerificationPerUser, caller.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        await accounts.RequestVerificationAsync(caller.UserId, cancellationToken);
        return null;
    }
}
