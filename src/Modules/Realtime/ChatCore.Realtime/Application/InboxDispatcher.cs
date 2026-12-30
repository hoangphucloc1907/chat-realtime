using System.Diagnostics;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Hosting;

namespace ChatCore.Realtime.Application;

/// <summary>Hands the entries of this gateway's stream to the connections they are for.</summary>
internal sealed class InboxDispatcher(
    IGatewayInbox inbox,
    LocalConnections connections,
    SessionGuard sessions,
    RealtimeMetrics metrics,
    TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var entry in inbox.ReadAsync(stoppingToken))
        {
            ActivityContext.TryParse(entry.TraceParent, null, isRemote: true, out var parent);
            switch (entry)
            {
                case DeliveryEntry delivery:
                    using (RealtimeMetrics.Activities.StartActivity("deliver", ActivityKind.Consumer, parent))
                    {
                        Deliver(delivery);
                    }

                    break;
                case CloseSessionEntry ended:
                    using (RealtimeMetrics.Activities.StartActivity("close session", ActivityKind.Consumer, parent))
                    {
                        connections.CloseSession(ended.SessionId);
                    }

                    break;
                case InterruptedEntry interrupted:
                    sessions.RecoverSoon(interrupted.Reason);
                    break;
                default:
                    break;
            }
        }
    }

    private void Deliver(DeliveryEntry entry)
    {
        var sent = 0;
        foreach (var device in entry.DeviceIds)
        {
            var connection = connections.Find(device);
            if (entry.Capability is { } needed && connection?.Capabilities.Contains(needed) != true)
            {
                continue; // The client did not say that it understands the frame (realtime-protocol §4).
            }

            // Only queues the frame, so one slow client does not delay the others.
            if (connection?.TrySend(entry.Frame) == true)
            {
                sent++;
                metrics.RecordQueueDepth(connection.Pending.Frames);
            }
        }

        metrics.CountSentFrames(sent);
        if (entry.ReceivedAt is { } receivedAt && sent > 0)
        {
            metrics.RecordDelivery(time.GetUtcNow() - receivedAt);
        }
    }
}
