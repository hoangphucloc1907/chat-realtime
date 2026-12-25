using System.Diagnostics;
using ChatCore.Realtime.Application.Ports;
using Microsoft.Extensions.Hosting;

namespace ChatCore.Realtime.Application;

/// <summary>Hands the entries of this gateway's stream to the connections of the target devices.</summary>
internal sealed class InboxDispatcher(
    IGatewayInbox inbox, LocalConnections connections, RealtimeMetrics metrics, TimeProvider time) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var entry in inbox.ReadAsync(stoppingToken))
        {
            ActivityContext.TryParse(entry.TraceParent, null, isRemote: true, out var parent);
            using var activity = RealtimeMetrics.Activities.StartActivity("deliver", ActivityKind.Consumer, parent);
            var sent = 0;
            foreach (var device in entry.DeviceIds)
            {
                // Only queues the frame, so one slow client does not delay the others.
                if (connections.Find(device)?.TrySend(entry.Frame) == true)
                {
                    sent++;
                }
            }

            metrics.CountSentFrames(sent);
            if (entry.ReceivedAt is { } receivedAt && sent > 0)
            {
                metrics.RecordDelivery(time.GetUtcNow() - receivedAt);
            }
        }
    }
}
