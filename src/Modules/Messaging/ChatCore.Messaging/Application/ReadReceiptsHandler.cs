using System.Text.Json.Serialization;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Realtime;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>ReceiptState in conversation.schema.json.</summary>
internal sealed record ReceiptStateView(Guid UserId, long LastDeliveredSeq, long LastReadSeq);

/// <summary>ReceiptCount in conversation.schema.json.</summary>
internal sealed record ReceiptCountView(long Seq, int DeliveredCount, int ReadCount);

/// <summary>ConversationReceipts in conversation.schema.json: exactly one of the two.</summary>
internal sealed record ConversationReceipts(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ReceiptStateView>? Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ReceiptCountView>? Counts);

/// <summary>
/// What the others have received and read, for a client that loads a conversation (OQ-038). The frames <c>receipt</c> and
/// <c>receipt.summary</c> carry on from here, so both read what may be told from <see cref="IReceiptStore"/>.
/// </summary>
internal sealed class ReadReceiptsHandler(IFeatureFlags flags, IReceiptStore store, IRateLimiter limiter)
{
    public async Task<Result<ConversationReceipts>> HandleAsync(
        Caller reader, Guid conversationId, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(ReceiptCommands.Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SyncPerUser, reader.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        var known = await store.ReadAsync(conversationId, reader.WorkspaceId, reader.UserId, cancellationToken);
        if (known is null)
        {
            return Failure.NotFound;
        }

        if (!known.IsCounted)
        {
            return new ConversationReceipts(
                [.. known.Others.Select(other => new ReceiptStateView(other.UserId, other.DeliveredSeq, other.ReadSeq))],
                Counts: null);
        }

        // Somebody who is removed between the two statements gets no numbers: only current members are authors here.
        var counts = await store.CountAsync(
            conversationId, afterSeq: 0, ReceiptSummaries.MaxMessages, reader.UserId, cancellationToken);
        return new ConversationReceipts(
            Items: null,
            [.. counts.Select(count => new ReceiptCountView(count.Seq, count.DeliveredCount, count.ReadCount))]);
    }
}
