using System.Text.Json;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record SendMessageCommand(
    Caller Sender,
    Guid ConversationId,
    Guid? ClientMsgId,
    string? Type,
    JsonElement? Content,
    JsonElement? Metadata,
    long? ReplyToSeq);

internal sealed record SentMessage(MessageView Message, bool Created);

/// <summary>
/// The send pipeline (flow F02): rate limits → before_persist hooks → transaction → ACK, and after_persist hooks in the background.
/// It knows no message type; adding one does not change it (QS-015).
/// </summary>
internal sealed class SendMessageHandler(
    BeforePersistPipeline beforePersist,
    IMessageStore store,
    IRateLimiter limiter,
    AfterPersistDispatcher afterPersist,
    MessagingMetrics metrics,
    TimeProvider time)
{
    private static readonly JsonElement _noMetadata = JsonDocument.Parse("{}").RootElement;

    public async Task<Result<SentMessage>> HandleAsync(
        SendMessageCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        if (await CheckLimitsAsync(command, cancellationToken) is { } limited)
        {
            metrics.CountSend("rate_limited");
            return limited;
        }

        var draft = ToDraft(command);
        if (draft.IsSuccess)
        {
            // Before the transaction, which holds the lock of the conversation and must be short (ADR-0007).
            draft = await beforePersist.RunAsync(
                draft.Value, new SendContext(command.Sender, PrincipalKinds.User), cancellationToken);
        }

        if (!draft.IsSuccess)
        {
            // A hook may refuse now what it allowed before. The answer to a resend is still the stored message, or the
            // client would show a message as failed that everyone else has received (ADR-0008).
            if (command.ClientMsgId is { } clientMsgId
                && await store.FindAsync(
                    command.ConversationId, command.Sender.WorkspaceId, command.Sender.UserId, clientMsgId, cancellationToken)
                    is { } earlier)
            {
                metrics.CountSend("duplicate");
                return new SentMessage(MessageView.For(command.Sender.UserId, earlier), Created: false);
            }

            metrics.CountSend(draft.Failure.Kind is FailureKind.Unavailable ? "unavailable" : "rejected");
            return draft.Failure;
        }

        var stored = await store.AppendAsync(
            new NewMessage(UuidV7.Create(time), command.Sender.WorkspaceId, command.Sender.UserId, draft.Value),
            cancellationToken);
        if (stored is null)
        {
            metrics.CountSend("not_found");
            return Failure.NotFound;
        }

        metrics.CountSend(stored.Created ? "created" : "duplicate");
        if (stored.Created)
        {
            // After the commit and without waiting: delivery decides only latency, never the ACK (ADR-0005, ADR-0008).
            var message = stored.Message;
            afterPersist.Enqueue(new PersistedMessage(
                message.Id,
                message.ConversationId,
                message.Seq,
                message.SenderId,
                command.Sender.DeviceId,
                draft.Value.ClientMsgId,
                message.Type,
                message.Content!.Value,
                message.Metadata,
                message.Fallback!,
                message.CreatedAt,
                receivedAt,
                stored.MembershipVersion));
        }

        return new SentMessage(MessageView.For(command.Sender.UserId, stored.Message), stored.Created);
    }

    /// <summary>
    /// The limits of BR-025. That of the conversation concerns its members only: somebody else must not be able to use it
    /// up, nor to learn from the answer that the conversation exists.
    /// </summary>
    private async Task<Failure?> CheckLimitsAsync(SendMessageCommand command, CancellationToken cancellationToken)
    {
        var perUser = RateLimitKey.For(RateLimitScope.SendPerUser, command.Sender.UserId);
        var decision = await limiter.AcquireAsync([perUser], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        var membership = await store.FindMembershipAsync(
            command.ConversationId, command.Sender.WorkspaceId, command.Sender.UserId, cancellationToken);
        if (membership is not { LeftAtSeq: null })
        {
            return null; // The transaction refuses the message, or finds the one that was sent before.
        }

        decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.SendPerConversation, command.ConversationId)], cancellationToken);
        if (decision.IsAllowed)
        {
            return null;
        }

        // The message was not sent, so it does not count for the user either.
        await limiter.ReturnAsync(perUser, CancellationToken.None);
        return Failure.RateLimited(decision.RetryAfter);
    }

    private static Result<MessageDraft> ToDraft(SendMessageCommand command)
    {
        if (command.ReplyToSeq is not null)
        {
            // Ignoring it would send the message without the quote the user sees (STORY-0312).
            return Failure.Invalid("/reply_to_seq", "unsupported", "Replies are not supported yet.");
        }

        return command switch
        {
            { ClientMsgId: null } => Required("/client_msg_id"),
            { Type: null } => Required("/type"),
            { Content: null } => Required("/content"),
            _ => new MessageDraft(
                command.ConversationId,
                command.ClientMsgId.Value,
                command.Type,
                command.Content.Value,
                command.Metadata ?? _noMetadata,
                Fallback: ""),
        };
    }

    private static Failure Required(string field) => Failure.Invalid(field, "required", "The field is required.");
}
