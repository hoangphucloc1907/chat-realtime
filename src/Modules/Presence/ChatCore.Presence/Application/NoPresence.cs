using ChatCore.Presence.Contracts;

namespace ChatCore.Presence.Application;

/// <summary>While the feature is switched off.</summary>
internal sealed class NoPresence : IPresenceConnections, IPresenceViewers
{
    public void Seen(Guid userId, Guid connectionId)
    {
    }

    public void Closed(Guid userId, Guid connectionId)
    {
    }

    public void Watch(Guid viewerId, Guid connectionId, IReadOnlyCollection<Guid> people, Func<PersonStatus, bool> send)
    {
    }

    public void Leave(Guid connectionId)
    {
    }
}
