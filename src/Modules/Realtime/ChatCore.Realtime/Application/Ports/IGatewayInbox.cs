namespace ChatCore.Realtime.Application.Ports;

/// <summary>What another role wants from this gateway.</summary>
internal abstract record InboxEntry(string? TraceParent);

/// <summary>A frame for some devices connected to this gateway.</summary>
internal sealed record DeliveryEntry(
    IReadOnlyList<Guid> DeviceIds, ReadOnlyMemory<byte> Frame, string? TraceParent, DateTimeOffset? ReceivedAt)
    : InboxEntry(TraceParent);

/// <summary>The session has ended.</summary>
internal sealed record CloseSessionEntry(Guid SessionId, string? TraceParent) : InboxEntry(TraceParent);

/// <summary>Reading was interrupted and goes on now; entries, and what this gateway has registered, may have been lost.</summary>
internal sealed record InterruptedEntry() : InboxEntry(TraceParent: null);

/// <summary>Port GatewayInbox (ADR-0005): what the other roles send to this gateway, in order.</summary>
internal interface IGatewayInbox
{
    /// <summary>Never ends by itself. After an interruption it continues after the last entry it returned.</summary>
    IAsyncEnumerable<InboxEntry> ReadAsync(CancellationToken cancellationToken);
}
