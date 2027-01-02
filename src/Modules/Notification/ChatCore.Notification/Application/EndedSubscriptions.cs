using ChatCore.Identity.Contracts;
using ChatCore.Notification.Application.Ports;
using ChatCore.Platform.Events;

namespace ChatCore.Notification.Application;

/// <summary>
/// A session has ended, also from another device: its browser gets nothing of this person any more (EVT-004). By session and
/// not by device, because the same device may have signed in again before this event arrives.
/// </summary>
internal sealed class EndedSubscriptions(IPushSubscriptionStore subscriptions) : IEventConsumer<SessionRevokedV1>
{
    public const string Name = "push-subscriptions";

    public Task HandleAsync(CloudEvent<SessionRevokedV1> received, CancellationToken cancellationToken) =>
        subscriptions.DeleteOfSessionAsync(received.Data.SessionId, cancellationToken);
}
