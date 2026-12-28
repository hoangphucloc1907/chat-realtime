namespace ChatCore.Realtime.Application.Ports;

/// <summary>What another role wants from this gateway.</summary>
internal abstract record InboxEntry(string? TraceParent);

/// <summary>
/// A frame for some devices connected to this gateway; with <paramref name="Capability"/>, only for those that have it.
/// </summary>
internal sealed record DeliveryEntry(
    IReadOnlyList<Guid> DeviceIds,
    ReadOnlyMemory<byte> Frame,
    string? TraceParent,
    DateTimeOffset? ReceivedAt,
    string? Capability = null)
    : InboxEntry(TraceParent);

/// <summary>The session has ended.</summary>
internal sealed record CloseSessionEntry(Guid SessionId, string? TraceParent) : InboxEntry(TraceParent);

/// <summary>
/// Entries were lost, and with <see cref="BrokerReconnected"/> perhaps also what this gateway has registered.
/// </summary>
/// <param name="Reason">For the clients: a value of <c>ResyncRequiredData.reason</c>.</param>
internal sealed record InterruptedEntry(string Reason) : InboxEntry(TraceParent: null)
{
    /// <summary>Reading was interrupted and goes on now. Meanwhile nobody could write.</summary>
    public const string BrokerReconnected = "broker_reconnected";

    /// <summary>This gateway was so far behind that entries were cut off before it has read them (ADR-0005 §4).</summary>
    public const string StreamTrimmed = "stream_trimmed";
}

/// <summary>Port GatewayInbox (ADR-0005): what the other roles send to this gateway, in order.</summary>
internal interface IGatewayInbox
{
    /// <summary>Never ends by itself. After an interruption it continues after the last entry it returned.</summary>
    IAsyncEnumerable<InboxEntry> ReadAsync(CancellationToken cancellationToken);
}
