using ChatCore.Presence.Contracts;

namespace ChatCore.Presence.Domain;

/// <summary>The values of <c>status</c> in the contract.</summary>
internal static class PresenceStatuses
{
    public const string Online = "online";
    public const string Offline = "offline";

    /// <summary>
    /// The viewer may not see this person. One answer for every reason, so that nobody can tell somebody who hides, or has
    /// blocked them (BR-018), from a stranger.
    /// </summary>
    public static PersonStatus Hidden(Guid userId) => new(userId, "hidden", null);
}
