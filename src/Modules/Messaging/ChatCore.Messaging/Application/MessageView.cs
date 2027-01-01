using System.Text.Json;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Contracts;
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
    JsonElement? Content,
    string? Fallback,
    JsonElement Metadata,
    string Status,
    object? ReplyTo,
    IReadOnlyList<JsonElement> Attachments,
    IReadOnlyList<object> Reactions,
    DateTime CreatedAt,
    DateTime? EditedAt,
    DateTime? DeletedAt,
    string? DeletedByRole)
{
    /// <summary>Only the sender of a message sees its client_msg_id (SEC-021).</summary>
    public static MessageView For(Guid reader, Message message) => Create(
        message.Id,
        message.ConversationId,
        message.Seq,
        message.ModSeq,
        message.SenderId,
        reader == message.SenderId ? message.ClientMsgId : null,
        message.Type,
        message.Content,
        message.Fallback,
        message.Metadata,
        message.CreatedAt,
        message.EditedAt,
        message.DeletedAt);

    public static MessageView From(PersistedMessage message, bool forSender) => Create(
        message.Id,
        message.ConversationId,
        message.Seq,
        modSeq: 0,
        message.SenderId,
        forSender ? message.ClientMsgId : null,
        message.Type,
        message.Content,
        message.Fallback,
        message.Metadata,
        message.CreatedAt);

    private static MessageView Create(
        Guid id,
        Guid conversationId,
        long seq,
        long modSeq,
        Guid senderId,
        Guid? clientMsgId,
        string type,
        JsonElement? content,
        string? fallback,
        JsonElement metadata,
        DateTimeOffset createdAt,
        DateTimeOffset? editedAt = null,
        DateTimeOffset? deletedAt = null)
    {
        var (blocks, attachments) = AttachmentBlocks.Split(content);
        return new MessageView(
            id,
            conversationId,
            seq,
            modSeq,
            senderId,
            SenderType: "user",
            clientMsgId,
            type,
            blocks,
            fallback,
            metadata,
            Status: "completed",
            ReplyTo: null,
            attachments,
            Reactions: [],
            // DateTime in UTC is written with the "Z" the contract asks for.
            createdAt.UtcDateTime,
            editedAt?.UtcDateTime,
            deletedAt?.UtcDateTime,
            DeletedByRole: null);
    }
}
