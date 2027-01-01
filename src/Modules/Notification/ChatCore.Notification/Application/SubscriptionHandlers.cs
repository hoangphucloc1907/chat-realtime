using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Notification.Application;

internal static class PushFeature
{
    /// <summary>Off: for a client it is as if there were no notifications, and it offers none.</summary>
    public const string Flag = "notifications.push";
}

internal sealed class ReadPublicKeyHandler(IFeatureFlags flags, VapidPublicKey key)
{
    public async Task<Result<string>> HandleAsync(CancellationToken cancellationToken) =>
        await flags.IsEnabledAsync(PushFeature.Flag, cancellationToken) ? key.Value : Failure.NotFound;
}

/// <summary>Stores where this browser receives notifications (FR-080, flow F10).</summary>
internal sealed class SubscribeHandler(
    IFeatureFlags flags,
    IRateLimiter limiter,
    PushHosts hosts,
    IPushSubscriptionStore subscriptions,
    TimeProvider time)
{
    /// <summary>ASSUMPTION: more browsers than anybody uses at a time. Each costs a request for every notification.</summary>
    public const int MaxPerPerson = 10;

    public async Task<Result<Guid>> HandleAsync(
        Caller caller, string? endpoint, string? p256dh, string? auth, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(PushFeature.Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        if (string.IsNullOrEmpty(endpoint))
        {
            return Failure.Required("/endpoint");
        }

        if (p256dh is null || !P256.IsPublicKey(p256dh))
        {
            return Failure.Invalid("/keys/p256dh", "invalid_format", "The key must be a P-256 public key in base64url.");
        }

        if (auth is null || !P256.IsAuthSecret(auth))
        {
            return Failure.Invalid("/keys/auth", "invalid_format", "The secret must be 16 bytes in base64url.");
        }

        if (!hosts.Allow(endpoint))
        {
            return new Failure(
                FailureKind.RuleViolation, "push.endpoint_not_allowed", "The address does not belong to a known push service.");
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.PushSubscriptionPerUser, caller.UserId)], cancellationToken);
        return decision.IsAllowed
            ? await subscriptions.SaveAsync(
                UuidV7.Create(time), caller, new PushAddress(endpoint, p256dh, auth), MaxPerPerson, cancellationToken)
            : Failure.RateLimited(decision.RetryAfter);
    }
}

/// <summary>Works also while the flag is off: nobody may be kept from turning notifications off.</summary>
internal sealed class UnsubscribeHandler(IPushSubscriptionStore subscriptions)
{
    /// <summary>Null when it is deleted. One of somebody else looks like one that does not exist (CG-28).</summary>
    public async Task<Failure?> HandleAsync(Caller caller, Guid id, CancellationToken cancellationToken) =>
        await subscriptions.DeleteAsync(caller.UserId, id, cancellationToken) ? null : Failure.NotFound;
}
