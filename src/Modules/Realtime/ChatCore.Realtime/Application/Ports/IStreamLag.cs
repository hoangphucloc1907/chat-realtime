namespace ChatCore.Realtime.Application.Ports;

/// <summary>Told by the adapter of <see cref="IGatewayInbox"/> how far this gateway is behind.</summary>
internal interface IStreamLag
{
    /// <summary>How long the oldest entry of the last read had waited; zero when there was none.</summary>
    void Set(TimeSpan lag);
}
