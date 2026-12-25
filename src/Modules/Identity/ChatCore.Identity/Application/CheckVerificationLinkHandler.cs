using System.Net;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Domain;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The account behind a link, for whoever received it.</summary>
internal sealed record VerificationLinkView(string Email);

/// <summary>
/// Tells whether the link of a verification e-mail can still be used, without using it up (FR-002, OQ-034). The e-mail
/// address in the answer is no secret here: with the token one can take over the account anyway.
/// </summary>
internal sealed class CheckVerificationLinkHandler(IRateLimiter limiter, IAccountStore accounts)
{
    private const int MaxTokenLength = 128;

    public async Task<Result<VerificationLinkView>> HandleAsync(
        string? token, IPAddress? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(token))
        {
            return Failure.Required("/token");
        }

        if (token.Length > MaxTokenLength)
        {
            return Failure.Invalid("/token", "too_long", $"At most {MaxTokenLength} characters are allowed.");
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.ForAddress(RateLimitScope.CheckVerificationLinkPerAddress, address)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        // The account may be completed or deleted between the two queries; then the link no longer works either.
        if (await accounts.FindUnverifiedAsync(OneTimeToken.Hash(token), cancellationToken) is { } userId
            && await accounts.FindRecipientAsync(userId, cancellationToken) is { Status: UserStatus.Unverified } owner)
        {
            return new VerificationLinkView(owner.Email);
        }

        return new Failure(
            FailureKind.Gone, "email_verification.invalid_link", "The link has expired or was already used.");
    }
}
