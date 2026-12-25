using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Application;

/// <summary>
/// The Message object of the contract (message.schema.json), the same in REST answers and WebSocket frames. Fields of
/// later stories have their empty value.
/// </summary>
internal sealed record MessageView(
    Guid Id,
    Guid ConversationId,
    long Seq,
    long ModSeq,
    Guid SenderId,
    string SenderType,
    Guid? ClientMsgId,
    string Type,
    IReadOnlyList<TextBlock> Content,
    string Fallback,
    IReadOnlyDictionary<string, object> Metadata,
    string Status,
    object? ReplyTo,
    IReadOnlyList<object> Attachments,
    IReadOnlyList<object> Reactions,
    DateTime CreatedAt,
    DateTime? EditedAt,
    DateTime? DeletedAt,
    string? DeletedByRole)
{
    /// <param name="message">The stored message.</param>
    /// <param name="forSender">Only the sender sees the client_msg_id (SEC-021).</param>
    public static MessageView From(Message message, bool forSender) => new(
        message.Id,
        message.ConversationId,
        message.Seq,
        ModSeq: 0,
        message.SenderId,
        SenderType: "user",
        forSender ? message.ClientMsgId : null,
        message.Type,
        message.Content,
        message.Fallback,
        Metadata: new Dictionary<string, object>(),
        Status: "completed",
        ReplyTo: null,
        Attachments: [],
        Reactions: [],
        // DateTime in UTC is written with the "Z" the contract asks for.
        message.CreatedAt.UtcDateTime,
        EditedAt: null,
        DeletedAt: null,
        DeletedByRole: null);
}
