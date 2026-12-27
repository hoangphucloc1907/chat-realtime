using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Realtime;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Hands a message to the gateways when the api has not done it: it died after the commit, stopped with a full queue, or
/// Valkey was away (ADR-0005 §6, FM-04). The event of the message was stored in the same transaction, so it always
/// arrives here. Decides nothing about correctness: clients find every message by its seq, and one that arrives twice is
/// shown once. So in doubt it delivers again.
/// </summary>
internal sealed class FanoutRepair(
    IMessageStore messages,
    IRecipients recipients,
    IRealtimeFanout realtime,
    IEnumerable<IBeforeDeliverHook> beforeDeliver,
    MembershipChangedHook membershipChanged,
    MessagingMetrics metrics,
    TimeProvider time) : IEventConsumer<MessageCreatedV1>
{
    /// <summary>The consumer group (events-catalog §3).</summary>
    public const string Name = "fanout-repair";

    /// <summary>ASSUMPTION (ADR-0005 §6): the api needs milliseconds, and gives up on a message after 5 s.</summary>
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(5);

    private readonly IBeforeDeliverHook[] _beforeDeliver = [.. beforeDeliver];

    public async Task HandleAsync(CloudEvent<MessageCreatedV1> received, CancellationToken cancellationToken)
    {
        var (conversation, seq) = (received.Data.ConversationId, received.Data.Seq);
        if (await realtime.IsDeliveredAsync(conversation, seq, cancellationToken))
        {
            metrics.CountRepair("not_needed");
            return;
        }

        // Events come one after the other, but all of them grow older during the same wait. So a backlog waits once.
        var age = time.GetUtcNow() - new DateTimeOffset(received.Time, TimeSpan.Zero);
        if (age < _patience)
        {
            // Never longer than that, also when the clock of the database is ahead of this one.
            await Task.Delay(age > TimeSpan.Zero ? _patience - age : _patience, time, cancellationToken);
            if (await realtime.IsDeliveredAsync(conversation, seq, cancellationToken))
            {
                metrics.CountRepair("not_needed");
                return;
            }
        }

        // As it is now, not as in the event: it may have been edited or recalled meanwhile.
        var found = await messages.ReadAsync(conversation, seq, seq + 1, cancellationToken);
        if (found is not [var message, ..] || message.Seq != seq)
        {
            metrics.CountRepair("gone");
            return;
        }

        // By read window, never from the cache: the list of the version after a removal lacks the person whose last message
        // is that removal (BR-008).
        var people = await recipients.FindAsync(conversation, seq, membershipVersion: null, cancellationToken);
        var isMarkExpired = age >= GatewayKeys.FanoutDoneLifetime;
        if (isMarkExpired && found is [_, var next])
        {
            // The mark would have expired by now, so probably this one was delivered. Whoever gets the next message, which
            // has an event of its own, finds a missing one by its seq. That keeps a long backlog from sending everything
            // again to people who have it. Left are those for whom this was the last one.
            people = [.. people.Except(await recipients.FindAsync(
                conversation, next.Seq, membershipVersion: null, cancellationToken))];
        }

        // It may have arrived in time, so its age must not count as a slow delivery (SLO-03).
        var receivedAt = isMarkExpired ? default : message.CreatedAt;
        var persisted = ToPersisted(message, receivedAt);
        var plan = new DeliveryPlan(people);
        foreach (var hook in _beforeDeliver)
        {
            plan = await hook.OnBeforeDeliverAsync(persisted, plan, cancellationToken);
        }

        await realtime.PublishAsync(
            [.. plan.Recipients
                // Only the author sees the client_msg_id (SEC-021).
                .GroupBy(person => person == message.SenderId)
                .Select(group => new Delivery([.. group], ExceptDeviceId: null, RealtimeFrame.Create(
                    time, "message.new", new { Message = MessageView.For(group.First(), message) })))],
            receivedAt,
            cancellationToken);
        // It waited in the same process, so it is missing as well. Does nothing for other types of messages.
        await membershipChanged.OnAfterPersistAsync(persisted, cancellationToken);
        await realtime.MarkDeliveredAsync(conversation, seq, cancellationToken);
        metrics.CountRepair(plan.Recipients.Count > 0 ? "delivered" : "superseded");
    }

    private static PersistedMessage ToPersisted(Message message, DateTimeOffset receivedAt) => new(
        message.Id,
        message.ConversationId,
        message.Seq,
        message.SenderId,
        SenderDeviceId: Guid.Empty, // Not stored. The sending device recognises its message by the client_msg_id.
        message.ClientMsgId,
        message.Type,
        message.Content ?? default,
        message.Metadata,
        message.Fallback ?? "",
        message.CreatedAt,
        receivedAt);
}
