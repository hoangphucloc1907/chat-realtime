namespace ChatCore.Realtime.Application.Ports;

/// <summary>A frame for some devices connected to this gateway.</summary>
internal sealed record InboxEntry(
    IReadOnlyList<Guid> DeviceIds, ReadOnlyMemory<byte> Frame, string? TraceParent, DateTimeOffset? ReceivedAt);

/// <summary>Port GatewayInbox (ADR-0005): what the other roles send to this gateway, in order.</summary>
internal interface IGatewayInbox
{
    /// <summary>Never ends by itself. After an interruption it continues after the last entry it returned.</summary>
    IAsyncEnumerable<InboxEntry> ReadAsync(CancellationToken cancellationToken);
}
