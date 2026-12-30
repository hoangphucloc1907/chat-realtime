using System.Collections.Concurrent;

namespace ChatCore.Realtime.Application;

/// <summary>The connections of this process.</summary>
internal sealed class LocalConnections
{
    private readonly ConcurrentDictionary<ClientConnection, byte> _all = new();
    private readonly ConcurrentDictionary<Guid, ClientConnection> _byDevice = new();
    private volatile bool _isStopping;

    public int Count => _byDevice.Count;

    /// <summary>Also those before hello: each of them has a socket and a buffer.</summary>
    public int Total => _all.Count;

    /// <summary>Every connection from its start, also before hello, so that it can be closed when the process stops.</summary>
    public void Track(ClientConnection connection)
    {
        _all.TryAdd(connection, 0);
        // After adding: either CloseAll sees the connection, or this sees that the process is stopping.
        if (_isStopping)
        {
            connection.Close(CloseCode.GoingAway);
        }
    }

    public void Untrack(ClientConnection connection) => _all.TryRemove(connection, out _);

    /// <summary>
    /// Makes this the connection of its device and closes the previous one: a device has at most one (realtime-protocol
    /// §2).
    /// </summary>
    public void Add(ClientConnection connection)
    {
        ClientConnection? previous = null;
        _byDevice.AddOrUpdate(
            connection.Identity.DeviceId,
            connection,
            (_, existing) =>
            {
                previous = existing;
                return connection;
            });
        previous?.Close(CloseCode.Replaced);
    }

    /// <summary>False when it was not added, or a newer connection of the device has taken its place.</summary>
    public bool Remove(ClientConnection connection) =>
        _byDevice.TryRemove(new KeyValuePair<Guid, ClientConnection>(connection.Identity.DeviceId, connection));

    /// <summary>To every connection after its hello. Only queues it.</summary>
    public void SendToAll(ReadOnlyMemory<byte> frame)
    {
        foreach (var (_, connection) in _byDevice)
        {
            connection.TrySend(frame);
        }
    }

    public ClientConnection? Find(Guid deviceId) => _byDevice.GetValueOrDefault(deviceId);

    /// <summary>The connections after their hello, one per device.</summary>
    public IReadOnlyCollection<ClientConnection> Open() => [.. _byDevice.Values];

    /// <summary>
    /// The sessions of all connections, also of those before hello, and of closing ones: these still send what waits,
    /// until their session ends. Without those that were refused before they had a session.
    /// </summary>
    public IReadOnlyCollection<Guid> Sessions() =>
        _all.Keys.Where(connection => connection.ClosedWith is not CloseCode.SessionEnded)
            .Select(connection => connection.Identity.SessionId)
            .Where(session => session != Guid.Empty)
            .ToHashSet();

    /// <summary>
    /// Closes every connection of a session that has ended, also those that are closing already. Looks at all of them:
    /// that takes less than a millisecond, and sessions rarely end.
    /// </summary>
    public void CloseSession(Guid sessionId)
    {
        foreach (var (connection, _) in _all)
        {
            if (connection.Identity.SessionId == sessionId)
            {
                connection.Close(CloseCode.SessionEnded);
            }
        }
    }

    /// <summary>
    /// Closes the connections whose session has expired by now, as far as this gateway knows: a refresh may have extended
    /// it. A client whose session goes on connects again with a new ticket, which says until when.
    /// </summary>
    public void CloseExpired(DateTimeOffset now) => Reconnect(connection => connection.Identity.SessionExpiresAt <= now);

    /// <summary>Lets every client connect again, with a new ticket.</summary>
    public void ReconnectAll() => Reconnect(_ => true);

    private void Reconnect(Func<ClientConnection, bool> which)
    {
        foreach (var (connection, _) in _all)
        {
            if (which(connection))
            {
                connection.Close(CloseCode.GoingAway);
            }
        }
    }

    /// <summary>Closes all connections, and every later one as soon as it is tracked.</summary>
    public void CloseAll(CloseCode code)
    {
        _isStopping = true;
        foreach (var connection in _all.Keys)
        {
            connection.Close(code);
        }
    }
}
