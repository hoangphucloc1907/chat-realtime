namespace ChatCore.Platform.Events;

internal readonly record struct SerializedEvent(string Stream, ReadOnlyMemory<byte> Body);

/// <summary>Port EventBus, publishing side (ADR-0014).</summary>
internal interface IEventBus
{
    /// <summary>
    /// Returns when the bus will still have the events after a crash; throws when that is not certain. The events may
    /// have been published in that case, so the caller publishes them again.
    /// </summary>
    Task PublishAsync(IReadOnlyList<SerializedEvent> events, CancellationToken cancellationToken);
}
