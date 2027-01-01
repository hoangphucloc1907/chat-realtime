using System.Text.Json;
using ChatCore.Media.Contracts;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Events;
using ChatCore.Platform.Json;

namespace ChatCore.Messaging.Application;

/// <summary>
/// The consumer message-attachments (events-catalog §3): when the file of a message is ready, was refused or is not
/// available, the message changes, and everybody who can read it gets <c>message.updated</c>. Takes the state of now from
/// Media, not from the event, so the order of events does not matter. A repetition changes nothing and sends the same
/// frame again, which clients ignore by its mod_seq.
/// </summary>
internal sealed class AttachmentUpdates(
    IAttachmentQuery attachments, IMessageAttachmentStore messages, RealtimeUpdates updates)
    : IEventConsumer<AttachmentReadyV1>, IEventConsumer<AttachmentRejectedV1>, IEventConsumer<AttachmentUnavailableV1>
{
    public const string Name = "message-attachments";

    public Task HandleAsync(CloudEvent<AttachmentReadyV1> received, CancellationToken cancellationToken) =>
        UpdateAsync(
            received.Data.AttachmentId, received.Data.ConversationId, received.Data.MessageSeq, received.Time, cancellationToken);

    public Task HandleAsync(CloudEvent<AttachmentRejectedV1> received, CancellationToken cancellationToken) =>
        UpdateAsync(
            received.Data.AttachmentId, received.Data.ConversationId, received.Data.MessageSeq, received.Time, cancellationToken);

    public Task HandleAsync(CloudEvent<AttachmentUnavailableV1> received, CancellationToken cancellationToken) =>
        UpdateAsync(
            received.Data.AttachmentId, received.Data.ConversationId, received.Data.MessageSeq, received.Time, cancellationToken);

    private async Task UpdateAsync(
        Guid attachmentId, Guid? conversationId, long? seq, DateTime at, CancellationToken cancellationToken)
    {
        // Without a place no message has the file yet. Media says it again when one does.
        if (conversationId is not { } conversation || seq is not { } place)
        {
            return;
        }

        var info = await attachments.FindOfMessageAsync(attachmentId, conversation, place, cancellationToken);
        if (await messages.SetAttachmentAsync(
            conversation,
            place,
            attachmentId,
            JsonSerializer.SerializeToElement(info, WireJson.Options),
            cancellationToken) is { } message)
        {
            await updates.MessageUpdatedAsync(
                message, "attachments", new DateTimeOffset(at, TimeSpan.Zero), cancellationToken);
        }
    }
}
