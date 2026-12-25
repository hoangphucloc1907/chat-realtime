using System.Diagnostics;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>Sends <c>message.new</c> to the connected devices of the members (ADR-0005 §2).</summary>
internal sealed class RealtimeFanoutHook(
    IMessageStore store,
    IRealtimeFanout realtime,
    IEnumerable<IBeforeDeliverHook> beforeDeliver,
    MessagingMetrics metrics,
    TimeProvider time) : IAfterPersistHook
{
    private readonly IBeforeDeliverHook[] _beforeDeliver = [.. beforeDeliver];

    public async ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken cancellationToken)
    {
        var started = time.GetTimestamp();
        var plan = new DeliveryPlan(
            await store.ListRecipientsAsync(message.ConversationId, message.Seq, cancellationToken));
        foreach (var hook in _beforeDeliver)
        {
            plan = await hook.OnBeforeDeliverAsync(message, plan, cancellationToken);
        }

        var others = plan.Recipients.Where(user => user != message.SenderId).ToArray();
        var deliveries = new List<Delivery> { new(others, null, CreateFrame(message, forSender: false)) };
        if (plan.Recipients.Contains(message.SenderId))
        {
            // The sending device has the message already, from the answer to its request.
            deliveries.Add(
                new Delivery([message.SenderId], message.SenderDeviceId, CreateFrame(message, forSender: true)));
        }

        await realtime.PublishAsync(deliveries, message.ReceivedAt, cancellationToken);
        await realtime.MarkDeliveredAsync(message.ConversationId, message.Seq, cancellationToken);
        metrics.RecordFanout(time.GetElapsedTime(started));
    }

    private byte[] CreateFrame(PersistedMessage message, bool forSender) => JsonSerializer.SerializeToUtf8Bytes(
        new
        {
            V = 1,
            Type = "message.new",
            Id = UuidV7.Create(time),
            Ts = time.GetUtcNow().UtcDateTime,
            Traceparent = Activity.Current?.Id,
            Data = new { Message = MessageView.From(message, forSender) },
        },
        WireJson.Options);
}
