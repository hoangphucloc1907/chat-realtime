namespace ChatCore.Presence.Contracts;

/// <summary>
/// What a gateway tells about its connections, so that others can see who is online (ADR-0011). Neither method waits or
/// throws: presence may be lost and is never in the way of messages.
/// </summary>
public interface IPresenceConnections
{
    /// <summary>The connection is open: after hello, and again with every sign of life of the client.</summary>
    void Seen(Guid userId, Guid connectionId);

    /// <summary>The connection has ended, for whatever reason. Also allowed for one that was never seen.</summary>
    void Closed(Guid userId, Guid connectionId);
}

/// <summary>The feature flag, which every role reads at startup.</summary>
public static class PresenceFeature
{
    public const string FlagKey = "Features:presence.status";
}
