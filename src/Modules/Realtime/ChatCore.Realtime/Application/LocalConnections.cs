using System.Collections.Concurrent;

namespace ChatCore.Realtime.Application;

/// <summary>The connections of this process.</summary>
internal sealed class LocalConnections
{
    private readonly ConcurrentDictionary<ClientConnection, byte> _all = new();
    private readonly ConcurrentDictionary<Guid, ClientConnection> _byDevice = new();
    private volatile bool _isStopping;

    public int Count => _byDevice.Count;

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

    public ClientConnection? Find(Guid deviceId) => _byDevice.GetValueOrDefault(deviceId);

    /// <summary>The sessions of all connections, also of those before hello.</summary>
    public IReadOnlyCollection<Guid> Sessions() =>
        _all.Keys.Where(connection => connection.ClosedWith is null)
            .Select(connection => connection.Identity.SessionId)
            .ToHashSet();

    /// <summary>
    /// Closes every connection of a session that has ended. Looks at all of them: that takes less than a millisecond, and
    /// sessions rarely end.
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
