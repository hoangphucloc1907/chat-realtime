using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Messaging.Application;

/// <summary>
/// Stores what clients report as delivered and read, and tells the other devices and the other members (ADR-0010, flows F06
/// and F07). Works in batches, so the number of writes depends on people and conversations, not on messages. The order of
/// the reports does not matter, and neither does one that comes twice, because the pointers only increase (INV-18).
/// </summary>
internal sealed partial class ReceiptApplier(
    IReceiptInbox inbox,
    IReceiptStore store,
    IRealtimeFanout realtime,
    ReceiptSummaries summaries,
    ReceiptOptions options,
    ReceiptMetrics metrics,
    TimeProvider time,
    ILogger<ReceiptApplier> logger) : BackgroundService
{
    /// <summary>The capability of realtime-protocol §4 without which nobody gets the receipts of others.</summary>
    public const string Capability = "receipts.v1";

    private static readonly TimeSpan _errorDelay = TimeSpan.FromMilliseconds(500);
    private readonly TimeSpan _window = TimeSpan.FromMilliseconds(options.BatchWindowMs);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The host starts its services one after the other, and the first read waits for the connection.
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = await inbox.ReadAsync(options.BatchSize, stoppingToken);
                if (batch.Ids.Count == 0)
                {
                    continue;
                }

                var started = time.GetTimestamp();
                await ApplyAsync(batch, stoppingToken);
                await inbox.AcknowledgeAsync(batch, stoppingToken);

                // The first report after a pause is applied at once; those that follow it are collected.
                var rest = _window - time.GetElapsedTime(started);
                if (batch.Ids.Count < options.BatchSize && rest > TimeSpan.Zero)
                {
                    await Task.Delay(rest, time, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The boundary of a consumer loop (CG-27). What was not acknowledged comes again.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogInterrupted(logger, exception);
                await Task.Delay(_errorDelay, time, stoppingToken)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task ApplyAsync(ReceiptBatch batch, CancellationToken cancellationToken)
    {
        metrics.RecordBatch(batch.Ids.Count);
        var merged = MergedReceipt.Merge(batch.Commands.Select(command => new ReceiptReport(
                command.ConversationId, command.UserId, command.DeviceId, command.DeliveredSeq ?? 0, command.ReadSeq ?? 0)))
            .ToDictionary(receipt => (receipt.ConversationId, receipt.UserId));
        if (merged.Count == 0)
        {
            return;
        }

        // First stored, then told: what a client is told, it also finds when it loads again.
        var advanced = await store.AdvanceAsync(merged.Values, includeUnchanged: batch.IsRepeated, cancellationToken);
        var deliveries = new List<Delivery>();
        foreach (var (stored, others, isCounted) in advanced)
        {
            if (isCounted)
            {
                summaries.Add(stored);
            }

            if (!batch.IsRepeated && !stored.HasMoved)
            {
                continue;
            }

            // What a repeated batch had stored before is not known any more, so then every device is told.
            var informed = batch.IsRepeated
                ? null : stored.FindInformedDevice(merged[(stored.ConversationId, stored.UserId)]);
            deliveries.Add(new Delivery([stored.UserId], informed, RealtimeFrame.Create(
                time,
                "read_marker",
                new { stored.ConversationId, LastReadSeq = stored.ReadSeq, LastDeliveredSeq = stored.DeliveredSeq })));
            if (others.Count > 0)
            {
                deliveries.Add(new Delivery(
                    others,
                    ExceptDeviceId: null,
                    RealtimeFrame.Create(
                        time,
                        "receipt",
                        new
                        {
                            stored.ConversationId,
                            Receipt = new
                            {
                                stored.UserId,
                                LastDeliveredSeq = stored.DeliveredSeq,
                                LastReadSeq = stored.ReadSeq,
                            },
                        }),
                    Capability));
            }
        }

        // The age of a report says nothing about the delivery of a message (SLO-03), so it is not passed on.
        await realtime.PublishAsync(deliveries, receivedAt: default, cancellationToken);
        var now = time.GetUtcNow();
        foreach (var command in batch.Commands)
        {
            metrics.RecordLag(now - command.At);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Receipts could not be applied; trying again")]
    private static partial void LogInterrupted(ILogger logger, Exception exception);
}
