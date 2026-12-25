using System.Text.Json;

namespace ChatCore.Messaging.Contracts;

/// <summary>EVT-015. Carries message content: a consumer must never log it (events-catalog §4).</summary>
public sealed record MessageCreatedV1(
    Guid ConversationId,
    string ConversationKind,
    long Seq,
    Guid MessageId,
    Guid SenderId,
    string SenderType,
    string Type,
    JsonElement Content,
    string Fallback,
    IReadOnlyList<Guid> AttachmentIds,
    long? ReplyToSeq,
    long MembershipVersion,
    DateTime CreatedAt)
{
    public const string EventType = "chatcore.messaging.message.created.v1";
}
