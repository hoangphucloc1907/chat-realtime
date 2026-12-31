namespace ChatCore.Presence.Application.Ports;

/// <summary>Port EphemeralBus (ADR-0005): signals that may get lost.</summary>
internal interface IEphemeralBus
{
    /// <summary><paramref name="receive"/> must not wait. It goes on by itself after an interruption.</summary>
    Task SubscribeAsync(string channel, Action<string> receive);

    Task UnsubscribeAsync(string channel);
}
