using ChatCore.Platform.Identity;

namespace ChatCore.Notification.Application.Ports;

/// <summary>What a browser gives out: where to send, and the keys that encrypt for it alone (RFC 8291).</summary>
internal sealed record PushAddress(string Endpoint, string P256dh, string Auth)
{
    /// <summary>Whoever knows the endpoint can recognise the browser by it, so none of this is ever in a log.</summary>
    public override string ToString() => nameof(PushAddress);
}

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
}
