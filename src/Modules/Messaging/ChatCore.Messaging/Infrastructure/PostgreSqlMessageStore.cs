using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlMessageStore(
    NpgsqlDataSource dataSource, IOutboxWriter outbox, MessageStoreMetrics metrics, TimeProvider time) : IMessageStore
{
    private static readonly EventType _messageCreated = EventType.Parse(MessageCreatedV1.EventType);

    // Locks the conversation row until the end of the transaction, so concurrent sends get their seq one after the
    // other. The EXISTS keeps people who are not members from taking that lock.
    private const string AllocateSeq = """
        UPDATE messaging.conversations c
           SET last_seq = last_seq + 1, last_activity_at = now(), updated_at = now()
         WHERE id = @conversation AND workspace_id = @workspace AND status = 'active'
           AND EXISTS (SELECT FROM messaging.conversation_members
                        WHERE conversation_id = c.id AND user_id = @sender AND left_at_seq IS NULL)
        RETURNING last_seq, membership_version, kind
        """;

    // Checked again under the lock, because the EXISTS above may have read the state from before it waited.
    private const string CheckMembership = """
        SELECT 1 FROM messaging.conversation_members
         WHERE conversation_id = @conversation AND user_id = @sender AND left_at_seq IS NULL
        """;

    private const string Insert = """
        INSERT INTO messaging.messages
          (conversation_id, seq, id, workspace_id, sender_id, client_msg_id, type, content, fallback, metadata)
        VALUES (@conversation, @seq, @id, @workspace, @sender, @client_msg_id, @type, @content, @fallback, @metadata)
        ON CONFLICT (conversation_id, sender_id, client_msg_id) DO NOTHING
        RETURNING id, seq, mod_seq, sender_id, client_msg_id, type, content, fallback, metadata, created_at, edited_at,
                  deleted_at
        """;

    private const string MarkReadBySender = """
        UPDATE messaging.conversation_members
           SET last_read_seq = @seq, last_delivered_seq = GREATEST(last_delivered_seq, @seq)
         WHERE conversation_id = @conversation AND user_id = @sender
        """;

    private const string FindByClientMsgId = """
        SELECT id, seq, mod_seq, sender_id, client_msg_id, type, content, fallback, metadata, created_at, edited_at,
               deleted_at
          FROM messaging.messages
         WHERE conversation_id = @conversation AND sender_id = @sender AND client_msg_id = @client_msg_id
           AND workspace_id = @workspace
        """;

    private const string FindMembership = """
        SELECT m.joined_at_seq, m.left_at_seq, c.last_seq, c.last_mod_seq, c.membership_version
          FROM messaging.conversation_members m JOIN messaging.conversations c ON c.id = m.conversation_id
         WHERE m.conversation_id = @conversation AND m.user_id = @user AND c.workspace_id = @workspace
           AND c.status = 'active'
        """;

    private const string ReadRange = """
        SELECT id, seq, mod_seq, sender_id, client_msg_id, type, content, fallback, metadata, created_at, edited_at,
               deleted_at
          FROM messaging.messages
         WHERE conversation_id = @conversation AND seq BETWEEN @first AND @last
         ORDER BY seq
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
            if (await AllocateSeqAsync(connection, message, cancellationToken) is not var (seq, membershipVersion, kind)
                || await ExecuteAsync(connection, CheckMembership, message, null, cancellationToken) is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                // A resend is answered even when the sender may no longer write: the message is stored, and the client
                // would otherwise show it as failed (ADR-0008).
                return await FindAsync(connection, message, cancellationToken) is { } earlier
                    ? new StoredMessage(earlier, Created: false)
                    : null;
            }

            if (await InsertAsync(connection, message, seq, cancellationToken) is { } stored)
            {
                await ExecuteAsync(connection, MarkReadBySender, message, seq, cancellationToken);
                await outbox.AddAsync(
                    ToEvent(stored, message.WorkspaceId, kind, membershipVersion), transaction, cancellationToken);
                // Not the token of the request: a client that disconnects during the commit would leave a message that is
                // stored but never delivered (CG-31).
                await transaction.CommitAsync(CancellationToken.None);
                return new StoredMessage(stored, Created: true);
            }

            // This client_msg_id is already stored. Rolling back gives the seq back, so there is no gap (INV-10).
            await transaction.RollbackAsync(cancellationToken);
        }

        var original = await FindAsync(connection, message, cancellationToken);
        return new StoredMessage(original!, Created: false);
    }

    /// <summary>Null when the client_msg_id is already stored.</summary>
    private static async Task<Message?> InsertAsync(
        NpgsqlConnection connection, NewMessage message, long seq, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, Insert, message, seq);
        return await ReadMessageAsync(command, message.Draft.ConversationId, cancellationToken);
    }

    /// <summary>
    /// The row as stored, so that the first answer and the answer to a resend are the same, down to the order of the
    /// fields in jsonb. Null when the statement returns no row.
    /// </summary>
    private static async Task<Message?> ReadMessageAsync(
        NpgsqlCommand command, Guid conversationId, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ToMessage(conversationId, reader) : null;
    }

    private static Membership ToMembership(NpgsqlDataReader row) => new(
        row.GetInt64(0),
        row.IsDBNull(1) ? null : row.GetInt64(1),
        row.GetInt64(2),
        row.GetInt64(3),
        row.GetInt64(4));

    private static Message ToMessage(Guid conversationId, NpgsqlDataReader row) => new(
        row.GetGuid(0),
        conversationId,
        row.GetInt64(1),
        row.GetInt64(2),
        row.GetGuid(3),
        row.IsDBNull(4) ? null : row.GetGuid(4),
        row.GetString(5),
        row.IsDBNull(6) ? null : ParseJson(row.GetString(6)),
        row.IsDBNull(7) ? null : row.GetString(7),
        ParseJson(row.GetString(8)),
        new DateTimeOffset(row.GetDateTime(9)),
        row.IsDBNull(10) ? null : new DateTimeOffset(row.GetDateTime(10)),
        row.IsDBNull(11) ? null : new DateTimeOffset(row.GetDateTime(11)));

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public async Task<Message?> FindAsync(
        Guid conversationId, Guid workspaceId, Guid senderId, Guid clientMsgId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await FindAsync(connection, conversationId, workspaceId, senderId, clientMsgId, cancellationToken);
    }

    private static Task<Message?> FindAsync(
        NpgsqlConnection connection, NewMessage message, CancellationToken cancellationToken) => FindAsync(
            connection,
            message.Draft.ConversationId,
            message.WorkspaceId,
            message.SenderId,
            message.Draft.ClientMsgId,
            cancellationToken);

    private static async Task<Message?> FindAsync(
        NpgsqlConnection connection,
        Guid conversationId,
        Guid workspaceId,
        Guid senderId,
        Guid clientMsgId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(FindByClientMsgId, connection);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("sender", senderId);
        command.Parameters.AddWithValue("client_msg_id", clientMsgId);
        return await ReadMessageAsync(command, conversationId, cancellationToken);
    }

    public async Task<Membership?> FindMembershipAsync(
        Guid conversationId, Guid workspaceId, Guid userId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(FindMembership);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ToMembership(reader) : null;
    }

    public async Task<IReadOnlyList<Message>> ReadAsync(
        Guid conversationId, long firstSeq, long lastSeq, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ReadRange);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("first", firstSeq);
        command.Parameters.AddWithValue("last", lastSeq);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var messages = new List<Message>();
        while (await reader.ReadAsync(cancellationToken))
        {
            messages.Add(ToMessage(conversationId, reader));
        }

        return messages;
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

    private async Task<(long Seq, long MembershipVersion, string Kind)?> AllocateSeqAsync(
        NpgsqlConnection connection, NewMessage message, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, AllocateSeq, message, null);
        var started = time.GetTimestamp();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        metrics.RecordLockWait(time.GetElapsedTime(started));
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2))
            : null;
    }

    private static OutboxEvent ToEvent(Message message, Guid workspaceId, string kind, long membershipVersion) => new(
        _messageCreated,
        message.ConversationId,
        workspaceId,
        new MessageCreatedV1(
            message.ConversationId,
            kind,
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

    private static async Task<object?> ExecuteAsync(
        NpgsqlConnection connection, string sql, NewMessage message, long? seq, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, sql, message, seq);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection connection, string sql, NewMessage message, long? seq)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("conversation", message.Draft.ConversationId);
        command.Parameters.AddWithValue("sender", message.SenderId);
        if (sql is AllocateSeq or Insert)
        {
            command.Parameters.AddWithValue("workspace", message.WorkspaceId);
        }

        if (seq is not null)
        {
            command.Parameters.AddWithValue("seq", seq.Value);
        }

        if (sql is Insert)
        {
            command.Parameters.AddWithValue("id", message.Id);
            command.Parameters.AddWithValue("client_msg_id", message.Draft.ClientMsgId);
            command.Parameters.AddWithValue("type", message.Draft.Type);
            command.Parameters.AddWithValue("content", NpgsqlDbType.Jsonb, message.Draft.Content.GetRawText());
            command.Parameters.AddWithValue("fallback", message.Draft.Fallback);
            command.Parameters.AddWithValue("metadata", NpgsqlDbType.Jsonb, message.Draft.Metadata.GetRawText());
        }

        return command;
    }
}
