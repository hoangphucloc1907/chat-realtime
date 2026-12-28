using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Realtime;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record AdvanceReceiptsCommand(
    Caller Reader, Guid ConversationId, long? DeliveredSeq, long? ReadSeq);

/// <summary>
/// The frames <c>ack_delivered</c> and <c>mark_read</c> for a client without a WebSocket (ADR-0010 §1). They take the same
/// way through the worker, so both have the same effect.
/// </summary>
internal sealed class AdvanceReceiptsHandler(
    IFeatureFlags flags, IMessageStore store, IRateLimiter limiter, IReceiptCommands commands, TimeProvider time)
{
    /// <summary>Null when the report was accepted. It is applied a moment later.</summary>
    public async Task<Failure?> HandleAsync(AdvanceReceiptsCommand command, CancellationToken cancellationToken)
    {
        var reader = command.Reader;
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

        if (command is { DeliveredSeq: null, ReadSeq: null })
        {
            return Failure.Required("/read_seq");
        }

        if (command.DeliveredSeq is < 0 or > ReceiptCommands.MaxSeq)
        {
            return OutOfRange("/delivered_seq");
        }

        if (command.ReadSeq is < 0 or > ReceiptCommands.MaxSeq)
        {
            return OutOfRange("/read_seq");
        }

        // Only for the answer. The worker checks again, because the person may be removed in between.
        if (await store.FindMembershipAsync(
            command.ConversationId, reader.WorkspaceId, reader.UserId, cancellationToken) is null)
        {
            return Failure.NotFound;
        }

        var isAccepted = await commands.TryAddAsync(
            [new ReceiptCommand(
                reader.UserId,
                reader.DeviceId,
                command.ConversationId,
                command.DeliveredSeq,
                command.ReadSeq,
                time.GetUtcNow())],
            cancellationToken);
        return isAccepted
            ? null
            : new Failure(
                FailureKind.Unavailable, "receipts.unavailable", "Read messages cannot be recorded at the moment.");
    }

    private static Failure OutOfRange(string field) =>
        Failure.Invalid(field, "out_of_range", "The seq is out of range.");
}
