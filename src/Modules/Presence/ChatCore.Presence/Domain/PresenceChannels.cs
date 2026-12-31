namespace ChatCore.Presence.Domain;

/// <summary>
/// Pub/Sub channels (data-model §4). They only say that something is different; what it is, each gateway reads together
/// with the rights of the viewer. So nothing about anybody is sent around, and a message that comes late or twice does no
/// harm.
/// </summary>
internal static class PresenceChannels
{
    /// <summary>User IDs, separated by commas: what these people may see has changed.</summary>
    public const string Rights = "ch:presence-acl";

    /// <summary>The state of a person, or whether they hide it.</summary>
    public static string Of(Guid userId) => $"ch:presence:{userId}";
}
