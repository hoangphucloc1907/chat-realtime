using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>
/// Finds a person by the exact username (FR-020, flow F18). Every reason for not finding somebody gives the same answer, so
/// nobody can collect usernames or learn about the state of an account (TH-11).
/// </summary>
internal sealed class LookupUserHandler(IFeatureFlags flags, IRateLimiter limiter, IUsernameLookup users)
{
    public const string Flag = "users.lookup";

    public async Task<Result<UserPublic>> HandleAsync(
        Caller caller, string? username, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        if (string.IsNullOrEmpty(username))
        {
            return Failure.Required("/username");
        }

        // Also for what cannot be a username.
        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.LookupUserPerUser, caller.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        username = username.ToLowerInvariant();
        // STORY-0901: somebody who has blocked the caller is not found either, with the same answer.
        return Username.IsValid(username)
            && await users.FindActiveAsync(caller.WorkspaceId, username, cancellationToken) is { } user
                ? user
                : Failure.NotFound;
    }
}
