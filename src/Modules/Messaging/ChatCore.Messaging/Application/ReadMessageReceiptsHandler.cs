using System.Text.Json.Serialization;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Realtime;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The answer in openapi.yaml: the names are missing in a large group (BR-015).</summary>
internal sealed record MessageReceipts(
    int DeliveredCount,
    int ReadCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? DeliveredUserIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? ReadUserIds);

/// <summary>
/// Who has received and who has read one message (FR-061). Every member may ask about every message they can read: in a small
/// group they know the pointers of everybody anyway, and in a large one the answer has no names.
/// </summary>
internal sealed class ReadMessageReceiptsHandler(IFeatureFlags flags, IReceiptStore store, IRateLimiter limiter)
{
    public async Task<Result<MessageReceipts>> HandleAsync(
        Caller reader, Guid conversationId, Guid messageId, CancellationToken cancellationToken)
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

        var recipients = await store.ReadMessageAsync(
            conversationId, reader.WorkspaceId, reader.UserId, messageId, cancellationToken);
        if (recipients is null)
        {
            return Failure.NotFound;
        }

        return new MessageReceipts(
            recipients.Delivered.Count,
            recipients.Read.Count,
            recipients.IsCounted ? null : recipients.Delivered,
            recipients.IsCounted ? null : recipients.Read);
    }
}
