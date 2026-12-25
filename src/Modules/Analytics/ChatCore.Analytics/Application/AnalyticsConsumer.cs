using ChatCore.Analytics.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Events;

namespace ChatCore.Analytics.Application;

/// <summary>
/// The consumer analytics (events-catalog §3): records who wrote in which conversation on which day, for KPI-01. Takes
/// only IDs and the time from the event, never the content.
/// </summary>
internal sealed class AnalyticsConsumer(ISenderActivityStore activity) : IEventConsumer<MessageCreatedV1>
{
    public const string Name = "analytics";

    public async Task HandleAsync(CloudEvent<MessageCreatedV1> received, CancellationToken cancellationToken)
    {
        var message = received.Data;
        // A system message has the person who caused it as its sender, but nobody has written it.
        if (message.SenderType != "user" || message.Type.StartsWith("system.", StringComparison.Ordinal))
        {
            return;
        }

        var workspaceId = received.WorkspaceId ?? throw new InvalidOperationException("The event has no workspace.");
        await activity.RecordAsync(
            workspaceId, message.ConversationId, message.SenderId, message.CreatedAt, cancellationToken);
    }
}
