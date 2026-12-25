using ChatCore.Identity.Contracts;
using ChatCore.Platform.Events;
using ChatCore.Realtime.Application.Ports;

namespace ChatCore.Realtime.Application;

/// <summary>
/// The consumer realtime-control of the worker role (events-catalog §3): closes the connections of a session that has
/// ended (flow F16). Everything goes by the ID of the session, never by the device, so a repeated or late event cannot hit
/// the next session of the same device.
/// </summary>
internal sealed class RealtimeControl(IEndedSessions ended, IGatewayControl gateways) : IEventConsumer<SessionRevokedV1>
{
    public const string Name = "realtime-control";

    /// <summary>
    /// The order matters, see <see cref="SessionGuard"/>. The first step is also what makes REST refuse the last access
    /// token when Valkey was away while the session ended: the api could not note it then.
    /// </summary>
    public async Task HandleAsync(CloudEvent<SessionRevokedV1> received, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(received);
        await ended.AddAsync(received.Data.SessionId, cancellationToken);
        await gateways.CloseSessionAsync(received.Data.SessionId, cancellationToken);
    }
}
