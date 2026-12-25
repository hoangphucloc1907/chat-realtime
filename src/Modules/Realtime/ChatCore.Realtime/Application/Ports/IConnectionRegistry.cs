namespace ChatCore.Realtime.Application.Ports;

/// <summary>Port ConnectionRegistry (ADR-0005 §1): which gateway holds the connection of a device.</summary>
internal interface IConnectionRegistry
{
    /// <summary>Points the device to this connection, whatever it pointed to before.</summary>
    Task RegisterAsync(Guid userId, Guid deviceId, Guid connectionId);

    /// <summary>
    /// Extends the entry. False, without a change, when the device has connected to another gateway in the meantime.
    /// </summary>
    Task<bool> RefreshAsync(Guid userId, Guid deviceId, Guid connectionId);

    /// <summary>Removes the entry, unless the device has a newer connection.</summary>
    Task RemoveAsync(Guid userId, Guid deviceId, Guid connectionId);

    /// <summary>
    /// Notes that this gateway has a connection of the session, so that the end of the session reaches it (flow F16); to be
    /// repeated. Apart from the route, which names only the newest connection of a device: an older one may still be open
    /// on another gateway. There is no removal: the entry expires, and an unnecessary one costs a single lookup.
    /// </summary>
    Task RegisterSessionAsync(Guid sessionId);

    /// <summary>Tells the other roles that this gateway is alive; to be repeated (ADR-0005 §8).</summary>
    Task AnnounceAsync();

    /// <summary>Tells the other roles to stop sending to this gateway.</summary>
    Task WithdrawAsync();

    /// <summary>Null when the api role has not published it yet.</summary>
    Task<int?> GetDataEpochAsync();
}
