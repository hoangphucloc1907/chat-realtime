using System.Diagnostics;
using System.Threading.Channels;
using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application;

internal sealed record FanoutItem(
    Message Message, Guid SenderDeviceId, DateTimeOffset ReceivedAt, ActivityContext Trace);

/// <summary>
/// Stored messages that wait for realtime delivery. Bounded: when delivery cannot keep up, messages are dropped here
/// and counted, and clients find them by seq.
/// </summary>
internal sealed class FanoutQueue(MessagingMetrics metrics)
{
    private const int Capacity = 10_000;

    private readonly Channel<FanoutItem> _items = Channel.CreateBounded<FanoutItem>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public ChannelReader<FanoutItem> Reader => _items.Reader;

    /// <summary>No more messages will come; the reader ends after the last one.</summary>
    public void Complete() => _items.Writer.TryComplete();

    public void Enqueue(FanoutItem item)
    {
        if (!_items.Writer.TryWrite(item))
        {
            metrics.CountFailedFanout("queue_full");
        }
    }
}
