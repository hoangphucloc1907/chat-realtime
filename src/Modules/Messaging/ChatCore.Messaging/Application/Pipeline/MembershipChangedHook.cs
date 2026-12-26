using System.Text.Json.Serialization;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Sends <c>membership.changed</c> to the devices of the people who were added or removed or whose role changed, with the
/// conversation as they see it now, or without it when nobody has access any more (BR-007). Everyone else learns it from
/// the system message. Best effort, like every frame: a sync of the inbox returns the same.
/// </summary>
internal sealed class MembershipChangedHook(IInboxStore inbox, IRealtimeFanout realtime, TimeProvider time)
    : IAfterPersistHook
{
    public async ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken cancellationToken)
    {
        var (change, people) = message.Type switch
        {
            MemberMessageHandler.Added => ("added", MemberMessageHandler.ReadTargets(message.Content)),
            MemberMessageHandler.Removed => ("removed", MemberMessageHandler.ReadTargets(message.Content)),
            MemberMessageHandler.Left => ("removed", [message.SenderId]),
            RoleMessageHandler.Changed => ("role_changed", [RoleMessageHandler.ReadTarget(message.Content)]),
            RoleMessageHandler.Transferred =>
                ("role_changed", [RoleMessageHandler.ReadTarget(message.Content), message.SenderId]),
            _ => ("", []),
        };
        if (people.Count == 0)
        {
            return;
        }

        var entries = await inbox.FindAsync(message.ConversationId, people, cancellationToken);
        await realtime.PublishAsync(
            [.. people.Select(person => new Delivery([person], ExceptDeviceId: null, RealtimeFrame.Create(time, "membership.changed", new Change(
                message.ConversationId,
                change,
                entries.TryGetValue(person, out var entry) ? ReadInboxHandler.ToView(person, entry) : null))))],
            message.ReceivedAt,
            cancellationToken);
    }

    /// <summary>MembershipChangedData in ws-frames.schema.json.</summary>
    private sealed record Change(
        Guid ConversationId,
        [property: JsonPropertyName("change")] string Kind,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ConversationSummaryView? Conversation);
}
