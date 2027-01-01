namespace ChatCore.Presence.Contracts;

/// <summary>
/// What a gateway tells about the pages that somebody has in front of them (BR-020). It does not depend on
/// <see cref="PresenceFeature"/> nor on whether a person hides their status: it is only about their own notifications, and
/// nobody else ever learns it. Does not wait or throw.
/// </summary>
public interface IPageActivity
{
    /// <summary>
    /// The page is visible on this device now, or was until now. While it stays visible, call it again with every ping: the
    /// client only reports changes. When it is hidden, or the connection has ended, there is nothing to say: the last time
    /// grows old by itself.
    /// </summary>
    void Visible(Guid userId, Guid deviceId);
}
