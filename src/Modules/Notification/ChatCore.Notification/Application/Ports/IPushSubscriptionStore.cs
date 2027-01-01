using ChatCore.Platform.Identity;

namespace ChatCore.Notification.Application.Ports;

/// <summary>What a browser gives out: where to send, and the keys that encrypt for it alone (RFC 8291).</summary>
internal sealed record PushAddress(string Endpoint, string P256dh, string Auth)
{
    /// <summary>Whoever knows the endpoint can recognise the browser by it, so none of this is ever in a log.</summary>
    public override string ToString() => nameof(PushAddress);
}

/// <param name="Id">Another one as soon as somebody else uses the browser.</param>
/// <param name="UserId">Whose it is.</param>
/// <param name="SessionId">The session that stored or confirmed it last.</param>
/// <param name="Address">Where to send.</param>
/// <param name="RetryAt">Its push service wants nothing for it before.</param>
internal sealed record SubscribedBrowser(
    Guid Id, Guid UserId, Guid SessionId, PushAddress Address, DateTimeOffset? RetryAt);

/// <summary>What came of an attempt to send.</summary>
/// <param name="Id">Of the subscription.</param>
/// <param name="IsReached">Otherwise it counts as a failure.</param>
/// <param name="RetryAt">When the push service wants to be asked again.</param>
internal readonly record struct Attempt(Guid Id, bool IsReached, DateTimeOffset? RetryAt);

internal interface IPushSubscriptionStore
{
    /// <summary>
    /// Stores or confirms it for the caller and returns its ID. An address that belonged to somebody else moves and gets
    /// another ID. Of one device only the newest stays, and of one person at most <paramref name="limit"/>: those confirmed
    /// longest ago are deleted.
    /// </summary>
    Task<Guid> SaveAsync(Guid id, Caller caller, PushAddress address, int limit, CancellationToken cancellationToken);

    /// <summary>False when the person has no such subscription.</summary>
    Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken);

    /// <summary>Those that this session stored or confirmed last. May be repeated.</summary>
    Task DeleteOfSessionAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>All browsers of these people.</summary>
    Task<IReadOnlyList<SubscribedBrowser>> FindAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    /// <summary>Unless somebody has stored or confirmed them in another session since they were read.</summary>
    Task DeleteAsync(IReadOnlyCollection<SubscribedBrowser> browsers, CancellationToken cancellationToken);

    Task RecordAsync(IReadOnlyCollection<Attempt> attempts, DateTimeOffset now, CancellationToken cancellationToken);
}
