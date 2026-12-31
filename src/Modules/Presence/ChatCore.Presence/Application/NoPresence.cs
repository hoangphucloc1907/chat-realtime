using ChatCore.Presence.Contracts;

namespace ChatCore.Presence.Application;

/// <summary>While the feature is switched off.</summary>
internal sealed class NoPresence : IPresenceConnections
{
    public void Seen(Guid userId, Guid connectionId)
    {
    }

    public void Closed(Guid userId, Guid connectionId)
    {
    }
}
