using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Tells connected devices that something they have has changed. For use cases, after the commit of the change. Best effort
/// like every frame: <c>GET …/changes</c> and the inbox return the same.
/// </summary>
internal sealed class RealtimeUpdates(
    IRecipients recipients, IInboxStore inbox, IUserDirectory directory, IRealtimeFanout realtime, TimeProvider time)
{
    /// <summary>
    /// Sends <c>message.updated</c> with the current state of the message to everybody whose read window contains it, also
    /// to people who have left (BR-008, OQ-029), and to all devices of whoever changed it.
    /// </summary>
    /// <param name="message">After the change, with its new mod_seq.</param>
    /// <param name="change">A value of <c>MessageUpdatedData.change</c>, such as <c>edited</c>.</param>
    /// <param name="receivedAt">When the API received the request.</param>
    /// <param name="cancellationToken">Ends the delivery.</param>
    public async Task MessageUpdatedAsync(
        Message message, string change, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        // The cached list knows only the current members.
        var people = await recipients.FindAsync(
            message.ConversationId, message.Seq, membershipVersion: null, cancellationToken);
        // Only the author sees the client_msg_id (SEC-021).
        var deliveries = people
            .GroupBy(person => person == message.SenderId)
            .Select(group => new Delivery([.. group], ExceptDeviceId: null, RealtimeFrame.Create(
                time,
                "message.updated",
                new
                {
                    message.ConversationId,
                    message.Seq,
                    message.ModSeq,
                    Change = change,
                    Message = MessageView.For(group.First(), message),
                })));
        await realtime.PublishAsync([.. deliveries], receivedAt, cancellationToken);
    }

    /// <summary>
    /// Sends <c>conversation.updated</c> to all devices of these people, to each with the conversation as they see it.
    /// Somebody without access gets nothing.
    /// </summary>
    public async Task ConversationUpdatedAsync(
        Guid workspaceId,
        Guid conversationId,
        IReadOnlyList<Guid> people,
        DateTimeOffset receivedAt,
        CancellationToken cancellationToken)
    {
        var entries = await inbox.FindAsync(conversationId, people, cancellationToken);
        // The other person of a 1-1.
        var peers = await directory.FindAsync(
            workspaceId, [.. entries.Values.Select(entry => entry.PeerId).OfType<Guid>().Distinct()], cancellationToken);
        await realtime.PublishAsync(
            [.. entries.Select(entry => new Delivery([entry.Key], ExceptDeviceId: null, RealtimeFrame.Create(
                time, "conversation.updated", new { Conversation = ReadInboxHandler.ToView(entry.Key, entry.Value, peers) })))],
            receivedAt,
            cancellationToken);
    }
}
