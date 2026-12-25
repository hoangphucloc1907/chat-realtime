using System.Diagnostics;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Messaging.Application;

/// <summary>Sends stored messages to the connected devices of the members (ADR-0005 §2).</summary>
internal sealed partial class FanoutDispatcher(
    FanoutQueue queue,
    IMessageStore store,
    IRealtimeFanout realtime,
    MessagingMetrics metrics,
    TimeProvider time,
    ILogger<FanoutDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _drainTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The web server has stopped by now, so the queue only gets shorter. Its messages are acknowledged already, and the
    /// recipients would not learn of them before the next message.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        queue.Complete();
        if (ExecuteTask is { } sending)
        {
            await Task.WhenAny(sending, Task.Delay(_drainTimeout, time, cancellationToken));
        }

        await base.StopAsync(cancellationToken);
        while (queue.Reader.TryRead(out _))
        {
            metrics.CountFailedFanout("shutdown");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(stoppingToken))
        {
            using var activity = MessagingMetrics.Activities.StartActivity(
                "fanout", ActivityKind.Producer, item.Trace);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            deadline.CancelAfter(_timeout);
            var started = time.GetTimestamp();
            try
            {
                await DeliverAsync(item, deadline.Token);
                metrics.RecordFanout(time.GetElapsedTime(started));
            }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27): one failed delivery must not stop the next.
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                metrics.CountFailedFanout("error");
                LogFailed(logger, item.Message.ConversationId, exception);
            }
        }
    }

    private async Task DeliverAsync(FanoutItem item, CancellationToken cancellationToken)
    {
        var message = item.Message;
        var recipients = await store.ListRecipientsAsync(message.ConversationId, message.Seq, cancellationToken);
        await realtime.PublishAsync(
            [
                new Delivery([.. recipients.Where(user => user != message.SenderId)], null, Frame(forSender: false)),
                new Delivery([message.SenderId], item.SenderDeviceId, Frame(forSender: true)),
            ],
            item.ReceivedAt,
            cancellationToken);

        byte[] Frame(bool forSender) => JsonSerializer.SerializeToUtf8Bytes(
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

    [LoggerMessage(LogLevel.Warning, "Realtime delivery failed in conversation {ConversationId}")]
    private static partial void LogFailed(ILogger logger, Guid conversationId, Exception exception);
}
