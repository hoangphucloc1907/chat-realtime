using System.Text.Json;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Contracts;

/// <summary>A message on its way through the hooks, not stored yet.</summary>
public sealed record MessageDraft(
    Guid ConversationId,
    Guid ClientMsgId,
    string Type,
    JsonElement Content,
    JsonElement Metadata,
    string Fallback);

public sealed record SendContext(Caller Sender, PrincipalKinds SenderKind);

/// <summary>
/// A stored message. ClientMsgId is null when no client sent it, as for system messages (ADR-0028). MembershipVersion is the
/// one of the conversation in the transaction that stored the message, so nobody came or went between the two; null when
/// that is not known (ADR-0005 §2).
/// </summary>
public sealed record PersistedMessage(
    Guid Id,
    Guid ConversationId,
    long Seq,
    Guid SenderId,
    Guid SenderDeviceId,
    Guid? ClientMsgId,
    string Type,
    JsonElement Content,
    JsonElement Metadata,
    string Fallback,
    DateTimeOffset CreatedAt,
    DateTimeOffset ReceivedAt,
    long? MembershipVersion = null);

/// <summary>
/// Runs before the transaction, in <see cref="Order"/>, and may reject the message or change the draft. Security checks
/// belong here: a hook that takes too long fails the request, it is never skipped. The hooks of the core use the orders
/// 100 (type and content) and 900 (fallback); size limits are applied after the last hook.
/// </summary>
public interface IBeforePersistHook
{
    int Order { get; }

    ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
        MessageDraft draft, SendContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Runs after the commit, outside of the request and independently of the other hooks. Best effort: it is lost when the process dies, so work that must
/// happen is an event consumer instead (extensibility §2.3).
/// </summary>
public interface IAfterPersistHook
{
    ValueTask OnAfterPersistAsync(PersistedMessage message, CancellationToken cancellationToken);
}

/// <param name="Recipients">The users whose devices get the message in realtime; includes the sender.</param>
public sealed record DeliveryPlan(IReadOnlyList<Guid> Recipients);

/// <summary>Runs once per message during the fan-out and may change who receives it in realtime.</summary>
public interface IBeforeDeliverHook
{
    ValueTask<DeliveryPlan> OnBeforeDeliverAsync(
        PersistedMessage message, DeliveryPlan plan, CancellationToken cancellationToken);
}
