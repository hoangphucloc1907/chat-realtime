using System.Collections.Concurrent;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatCore.Messaging.Application;

/// <summary>
/// Tells the authors in groups of more than 50 people how many have received and read their messages: every 2 seconds and in
/// one frame, instead of one frame per reader and member (BR-015, ADR-0010 §3). What is waiting here is only in memory. If
/// it is lost, the next reader brings the right numbers, because they are counted and not added up.
/// </summary>
internal sealed partial class ReceiptSummaries(
    IReceiptStore store, IRealtimeFanout realtime, TimeProvider time, ILogger<ReceiptSummaries> logger)
    : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(2);

    /// <summary>ASSUMPTION: nobody watches the numbers of older messages; the details of a message have them (FR-061).</summary>
    private const int MaxMessages = 100;

    private const int MaxItems = 50; // ReceiptSummaryData in ws-frames.schema.json.
    private readonly ConcurrentDictionary<Guid, long> _changedAfter = new();

    /// <param name="receipt">The pointers that have moved.</param>
    /// <param name="isRepeated">Where they were before is not known any more.</param>
    public void Add(StoredReceipt receipt, bool isRepeated)
    {
        var delivered = receipt.DeliveredSeq > receipt.DeliveredBefore ? receipt.DeliveredBefore : long.MaxValue;
        var read = receipt.ReadSeq > receipt.ReadBefore ? receipt.ReadBefore : long.MaxValue;
        Add(receipt.ConversationId, isRepeated ? 0 : Math.Min(delivered, read));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var conversation in _changedAfter.Keys)
                {
                    if (_changedAfter.TryRemove(conversation, out var after))
                    {
                        await TellAsync(conversation, after, stoppingToken);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The worker stops.
        }
    }

    private async Task TellAsync(Guid conversation, long after, CancellationToken cancellationToken)
    {
        try
        {
            var counts = await store.CountAsync(conversation, after, MaxMessages, cancellationToken);
            await realtime.PublishAsync(
                [.. counts.GroupBy(count => count.SenderId).SelectMany(author => author.Chunk(MaxItems).Select(items =>
                    new Delivery(
                        [author.Key],
                        ExceptDeviceId: null,
                        RealtimeFrame.Create(
                            time,
                            "receipt.summary",
                            new
                            {
                                ConversationId = conversation,
                                Items = items.Select(item => new { item.Seq, item.DeliveredCount, item.ReadCount }),
                            }),
                        ReceiptApplier.Capability)))],
                receivedAt: default,
                cancellationToken);
        }
#pragma warning disable CA1031 // The boundary of a background loop (CG-27).
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogFailed(logger, exception);
            Add(conversation, after); // In the next round.
        }
    }

    private void Add(Guid conversation, long after) =>
        _changedAfter.AddOrUpdate(conversation, after, (_, earlier) => Math.Min(earlier, after));

    [LoggerMessage(LogLevel.Warning, "The numbers of readers could not be sent; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
