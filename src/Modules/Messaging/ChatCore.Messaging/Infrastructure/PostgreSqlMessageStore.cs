using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Json;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlMessageStore(NpgsqlDataSource dataSource) : IMessageStore
{
    // Locks the conversation row until the end of the transaction, so concurrent sends get their seq one after the
    // other. The EXISTS keeps people who are not members from taking that lock.
    private const string AllocateSeq = """
        UPDATE messaging.conversations c
           SET last_seq = last_seq + 1, last_activity_at = now(), updated_at = now()
         WHERE id = @conversation AND workspace_id = @workspace AND status = 'active'
           AND EXISTS (SELECT FROM messaging.conversation_members
                        WHERE conversation_id = c.id AND user_id = @sender AND left_at_seq IS NULL)
        RETURNING last_seq
        """;

    // Checked again under the lock, because the EXISTS above may have read the state from before it waited.
    private const string CheckMembership = """
        SELECT 1 FROM messaging.conversation_members
         WHERE conversation_id = @conversation AND user_id = @sender AND left_at_seq IS NULL
        """;

    private const string Insert = """
        INSERT INTO messaging.messages
          (conversation_id, seq, id, workspace_id, sender_id, client_msg_id, type, content, fallback)
        VALUES (@conversation, @seq, @id, @workspace, @sender, @client_msg_id, @type, @content, @fallback)
        ON CONFLICT (conversation_id, sender_id, client_msg_id) DO NOTHING
        RETURNING created_at
        """;

    private const string MarkReadBySender = """
        UPDATE messaging.conversation_members
           SET last_read_seq = @seq, last_delivered_seq = GREATEST(last_delivered_seq, @seq)
         WHERE conversation_id = @conversation AND user_id = @sender
        """;

    private const string FindByClientMsgId = """
        SELECT id, seq, type, content, fallback, created_at
          FROM messaging.messages
         WHERE conversation_id = @conversation AND sender_id = @sender AND client_msg_id = @client_msg_id
           AND workspace_id = @workspace
        """;

    private const string ListRecipients = """
        SELECT user_id FROM messaging.conversation_members
         WHERE conversation_id = @conversation AND joined_at_seq < @seq AND (left_at_seq IS NULL OR @seq <= left_at_seq)
        """;

    public async Task<StoredMessage?> AppendAsync(NewMessage message, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            if (await ExecuteAsync(connection, AllocateSeq, message, null, cancellationToken) is not long seq
                || await ExecuteAsync(connection, CheckMembership, message, null, cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                // A resend is answered even when the sender may no longer write: the message is stored, and the client
                // would otherwise show it as failed (ADR-0008).
                return await FindStoredAsync(connection, message, cancellationToken);
            }

            if (await ExecuteAsync(connection, Insert, message, seq, cancellationToken) is DateTime createdAt)
            {
                await ExecuteAsync(connection, MarkReadBySender, message, seq, cancellationToken);
                // Not the token of the request: a client that disconnects during the commit would leave a message that is
                // stored but never delivered (CG-31).
                await transaction.CommitAsync(CancellationToken.None);
                return new StoredMessage(ToMessage(message, message.Id, seq, message.Content, message.Fallback, createdAt), true);
            }

            // This client_msg_id is already stored. Rolling back gives the seq back, so there is no gap (INV-10).
            await transaction.RollbackAsync(cancellationToken);
        }

        return await FindStoredAsync(connection, message, cancellationToken);
    }

    private static async Task<StoredMessage?> FindStoredAsync(
        NpgsqlConnection connection, NewMessage message, CancellationToken cancellationToken)
    {
        await using var find = CreateCommand(connection, FindByClientMsgId, message, null);
        await using var reader = await find.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new StoredMessage(
            ToMessage(
                message with { Type = reader.GetString(2) },
                reader.GetGuid(0),
                reader.GetInt64(1),
                JsonSerializer.Deserialize<TextBlock[]>(reader.GetString(3), WireJson.Options)!,
                reader.GetString(4),
                reader.GetDateTime(5)),
            Created: false);
    }

    public async Task<IReadOnlyList<Guid>> ListRecipientsAsync(
        Guid conversationId, long seq, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ListRecipients);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("seq", seq);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var users = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken))
        {
            users.Add(reader.GetGuid(0));
        }

        return users;
    }

    private static async Task<object?> ExecuteAsync(
        NpgsqlConnection connection, string sql, NewMessage message, long? seq, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, sql, message, seq);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection connection, string sql, NewMessage message, long? seq)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("conversation", message.ConversationId);
        command.Parameters.AddWithValue("sender", message.SenderId);
        if (sql is AllocateSeq or Insert or FindByClientMsgId)
        {
            command.Parameters.AddWithValue("workspace", message.WorkspaceId);
        }

        if (sql is Insert or FindByClientMsgId)
        {
            command.Parameters.AddWithValue("client_msg_id", message.ClientMsgId);
        }

        if (seq is not null)
        {
            command.Parameters.AddWithValue("seq", seq.Value);
        }

        if (sql is Insert)
        {
            command.Parameters.AddWithValue("id", message.Id);
            command.Parameters.AddWithValue("type", message.Type);
            command.Parameters.AddWithValue(
                "content", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(message.Content, WireJson.Options));
            command.Parameters.AddWithValue("fallback", message.Fallback);
        }

        return command;
    }

    private static Message ToMessage(
        NewMessage source, Guid id, long seq, IReadOnlyList<TextBlock> content, string fallback, DateTime createdAt) =>
        new(
            id,
            source.ConversationId,
            seq,
            source.SenderId,
            source.ClientMsgId,
            source.Type,
            content,
            fallback,
            new DateTimeOffset(createdAt));
}
