using System.Diagnostics;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Sends <c>membership.changed</c> to the devices of the people who were added or removed, with the conversation as they
/// see it now. Everyone else learns it from the system message. Best effort, like every frame: a sync of the inbox
/// returns the same.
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
            _ => ("", []),
        };
        if (people.Count == 0)
        {
            return;
        }

        var entries = await inbox.FindAsync(message.ConversationId, people, cancellationToken);
        await realtime.PublishAsync(
            [.. entries.Select(entry => new Delivery(
                [entry.Key], ExceptDeviceId: null, CreateFrame(change, ReadInboxHandler.ToView(entry.Key, entry.Value))))],
            message.ReceivedAt,
            cancellationToken);
    }

    private byte[] CreateFrame(string change, ConversationSummaryView conversation) => JsonSerializer.SerializeToUtf8Bytes(
        new
        {
            V = 1,
            Type = "membership.changed",
            Id = UuidV7.Create(time),
            Ts = time.GetUtcNow().UtcDateTime,
            Traceparent = Activity.Current?.Id,
            Data = new { ConversationId = conversation.Id, Change = change, Conversation = conversation },
        },
        WireJson.Options);
}
