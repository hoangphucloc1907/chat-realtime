namespace ChatCore.Messaging.Application.Ports;

/// <summary>One frame for all connected devices of some users, except the device that caused it.</summary>
internal sealed record Delivery(IReadOnlyCollection<Guid> UserIds, Guid? ExceptDeviceId, ReadOnlyMemory<byte> Frame);

/// <summary>Port RealtimeFanout (ADR-0005). Best effort: a client finds a missed message by its seq.</summary>
internal interface IRealtimeFanout
{
    Task PublishAsync(
        IReadOnlyCollection<Delivery> deliveries, DateTimeOffset receivedAt, CancellationToken cancellationToken);

    /// <summary>
    /// Leaves a mark for a minute. A consumer of message.created delivers messages without one again (ADR-0005 §6).
    /// </summary>
    Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken);

    /// <summary>Whether the mark is there. A minute after the delivery it is not any more.</summary>
    Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken);
}
