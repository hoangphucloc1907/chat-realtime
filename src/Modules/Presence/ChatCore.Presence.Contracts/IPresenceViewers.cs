namespace ChatCore.Presence.Contracts;

/// <summary>
/// Tells clients about the people they have on screen (ADR-0011 §3). Neither method waits or throws, as with
/// <see cref="IPresenceConnections"/>.
/// </summary>
public interface IPresenceViewers
{
    /// <summary>The most people of one list (realtime-protocol §12).</summary>
    const int MaxPeople = 100;

    /// <summary>
    /// Replaces the list of this connection. <paramref name="send"/> gets the current state of everybody on it, and then
    /// each change, as far as the viewer may see it; it must not wait, and returns false when it could not take the frame.
    /// </summary>
    void Watch(Guid viewerId, Guid connectionId, IReadOnlyCollection<Guid> people, Func<PersonStatus, bool> send);

    /// <summary>The connection has ended. Also allowed for one that never had a list.</summary>
    void Leave(Guid connectionId);
}
