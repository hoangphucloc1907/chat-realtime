using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

/// <summary>Stores the system message of a change to a group, inside the transaction of the change (INV-22).</summary>
internal static class SystemMessageRows
{
    private static readonly EventType _messageCreated = EventType.Parse(MessageCreatedV1.EventType);

    // client_msg_id stays null: no client sent this message (ADR-0028).
    private const string Insert = """
        INSERT INTO messaging.messages
          (conversation_id, seq, id, workspace_id, sender_id, type, content, fallback, metadata)
        VALUES (@conversation, @seq, @id, @workspace, @sender, @type, @content, @fallback, @metadata)
        RETURNING id, seq, mod_seq, sender_id, client_msg_id, type, content, fallback, metadata, created_at, edited_at,
                  deleted_at
        """;

    /// <param name="connection">With the transaction, in which <paramref name="seq"/> was allocated.</param>
    /// <param name="workspaceId">The workspace of the conversation.</param>
    /// <param name="senderId">Who caused the message.</param>
    /// <param name="seq">Its position.</param>
    /// <param name="id">Its ID.</param>
    /// <param name="draft">It has passed the hooks.</param>
    /// <param name="cancellationToken">Used until the commit.</param>
    public static async Task<Message> InsertAsync(
        NpgsqlConnection connection,
        Guid workspaceId,
        Guid senderId,
        long seq,
        Guid id,
        MessageDraft draft,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(Insert, connection);
        command.Parameters.AddWithValue("conversation", draft.ConversationId);
        command.Parameters.AddWithValue("seq", seq);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("sender", senderId);
        command.Parameters.AddWithValue("type", draft.Type);
        command.Parameters.AddWithValue("content", NpgsqlDbType.Jsonb, draft.Content.GetRawText());
        command.Parameters.AddWithValue("fallback", draft.Fallback);
        command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, draft.Metadata.GetRawText());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return MessageRow.Read(reader, draft.ConversationId);
    }

    public static OutboxEvent ToEvent(Message message, Guid workspaceId, long membershipVersion) => new(
        _messageCreated,
        message.ConversationId,
        workspaceId,
        new MessageCreatedV1(
            message.ConversationId,
            ConversationKind: "group",
            message.Seq,
            message.Id,
            message.SenderId,
            SenderType: "user",
            message.Type,
            message.Content!.Value,
            message.Fallback!,
            AttachmentIds: [],
            ReplyToSeq: null,
            membershipVersion,
            message.CreatedAt.UtcDateTime));
}
