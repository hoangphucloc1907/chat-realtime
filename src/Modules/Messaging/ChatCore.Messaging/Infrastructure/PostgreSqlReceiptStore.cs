using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlReceiptStore(NpgsqlDataSource dataSource) : IReceiptStore
{
    /// <summary>BR-015.</summary>
    private const int LargestGroupWithNames = 50;

    // Whose pointers the others may learn: not those of a former member (BR-008), nor of somebody who has not accepted the
    // conversation (BR-019). The frames and GET …/receipts both ask here, so that they cannot say different things.
    private const string IsTold = "m.left_at_seq IS NULL AND m.request_state NOT IN ('pending', 'declined')";

    // Shorter than deadlock_timeout (1 s by default). Sending and changes of the members lock rows of members too, and if
    // two of them ever wait for each other, this batch gives up and comes again, not the request of a user.
    private const string LimitWaiting = "SELECT set_config('lock_timeout', '500ms', true)";

    // The rows are locked in one order, so that two workers do not wait for each other. When somebody else has changed a row
    // since the statement began, PostgreSQL compares again with the new values once it has the lock, so a pointer cannot go
    // back. LEAST ignores NULL: an open window has no end.
    private const string Advance = $$"""
        WITH report AS (
          SELECT * FROM unnest(@conversations, @users, @delivered, @read)
                     AS each (conversation_id, user_id, delivered_seq, read_seq)
        ), member AS (
          SELECT m.conversation_id, m.user_id, c.member_count,
                 {{IsTold}} AS is_told,
                 LEAST(report.delivered_seq, c.last_seq, m.left_at_seq) AS delivered_seq,
                 LEAST(report.read_seq, c.last_seq, m.left_at_seq) AS read_seq
            FROM report
            JOIN messaging.conversation_members m USING (conversation_id, user_id)
            JOIN messaging.conversations c ON c.id = m.conversation_id
           WHERE c.status = 'active'
           ORDER BY m.conversation_id, m.user_id
             FOR NO KEY UPDATE OF m
        )
        UPDATE messaging.conversation_members m
           SET last_delivered_seq = GREATEST(m.last_delivered_seq, member.delivered_seq),
               last_read_seq = GREATEST(m.last_read_seq, member.read_seq)
          FROM member
         WHERE m.conversation_id = member.conversation_id AND m.user_id = member.user_id
           AND (@all OR member.delivered_seq > m.last_delivered_seq OR member.read_seq > m.last_read_seq
                OR member.is_told AND member.member_count > @largest AND member.read_seq = m.last_read_seq)
        RETURNING m.conversation_id, m.user_id, new.last_delivered_seq, new.last_read_seq,
                  old.last_delivered_seq, old.last_read_seq,
                  CASE WHEN member.is_told AND member.member_count <= @largest THEN ARRAY(
                    SELECT o.user_id FROM messaging.conversation_members o
                     WHERE o.conversation_id = m.conversation_id AND o.left_at_seq IS NULL AND o.user_id <> m.user_id)
                  ELSE '{}' END,
                  member.is_told AND member.member_count > @largest
        """;

    // One statement, so the right to read and the pointers are from the same moment. No row: no access; a row without a
    // member: there is nobody to tell about, or the group is large.
    private const string Read = $"""
        SELECT c.member_count > @largest, m.user_id, m.last_delivered_seq, m.last_read_seq
          FROM messaging.conversations c
          JOIN messaging.conversation_members reader
            ON reader.conversation_id = c.id AND reader.user_id = @reader AND reader.left_at_seq IS NULL
          LEFT JOIN messaging.conversation_members m
            ON c.member_count <= @largest AND m.conversation_id = c.id AND m.user_id <> @reader AND {IsTold}
         WHERE c.id = @conversation AND c.workspace_id = @workspace AND c.status = 'active'
         ORDER BY m.user_id
        """;

    // As in Count: without system messages, and without people who joined after the message. One row without a person when
    // nobody has received it, so that it differs from a message that is not there.
    private const string ReadMessage = $"""
        SELECT c.member_count > @largest, m.user_id, m.last_read_seq >= s.seq
          FROM messaging.conversations c
          JOIN messaging.conversation_members reader
            ON reader.conversation_id = c.id AND reader.user_id = @reader AND reader.left_at_seq IS NULL
          JOIN messaging.messages s
            ON s.conversation_id = c.id AND s.id = @message AND s.client_msg_id IS NOT NULL AND s.seq > reader.joined_at_seq
          LEFT JOIN messaging.conversation_members m
            ON m.conversation_id = c.id AND m.user_id <> s.sender_id AND {IsTold} AND m.joined_at_seq < s.seq
           AND m.last_delivered_seq >= s.seq
         WHERE c.id = @conversation AND c.workspace_id = @workspace AND c.status = 'active'
         ORDER BY m.user_id
        """;

    // System messages have no client_msg_id, and nobody waits for them to be read. The author is compared last, so that the
    // newest messages of the conversation are read and not its whole history.
    private const string Count = $"""
        SELECT message.sender_id, message.seq,
               count(*) FILTER (WHERE m.last_delivered_seq >= message.seq)::int,
               count(*) FILTER (WHERE m.last_read_seq >= message.seq)::int
          FROM (SELECT s.seq, s.sender_id
                  FROM messaging.messages s
                  JOIN messaging.conversation_members author
                    ON author.conversation_id = s.conversation_id AND author.user_id = s.sender_id
                   AND author.left_at_seq IS NULL AND author.joined_at_seq < s.seq
                 WHERE s.conversation_id = @conversation AND s.seq > @after AND s.client_msg_id IS NOT NULL
                 ORDER BY s.seq DESC LIMIT @limit) message
          JOIN messaging.conversation_members m
            ON m.conversation_id = @conversation AND {IsTold} AND m.joined_at_seq < message.seq
           AND m.user_id <> message.sender_id
         WHERE @author IS NULL OR message.sender_id = @author
         GROUP BY message.sender_id, message.seq
         ORDER BY message.seq
        """;

    public async Task<IReadOnlyList<AdvancedReceipt>> AdvanceAsync(
        IReadOnlyCollection<MergedReceipt> receipts, bool includeUnchanged, CancellationToken cancellationToken)
    {
        // Both commands of a batch run in one transaction, so the limit ends with it.
        await using var batch = dataSource.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand(LimitWaiting));
        var advance = new NpgsqlBatchCommand(Advance);
        advance.Parameters.AddWithValue("conversations", receipts.Select(receipt => receipt.ConversationId).ToArray());
        advance.Parameters.AddWithValue("users", receipts.Select(receipt => receipt.UserId).ToArray());
        advance.Parameters.AddWithValue("delivered", receipts.Select(receipt => receipt.DeliveredSeq).ToArray());
        advance.Parameters.AddWithValue("read", receipts.Select(receipt => receipt.ReadSeq).ToArray());
        advance.Parameters.AddWithValue("all", includeUnchanged);
        advance.Parameters.AddWithValue("largest", LargestGroupWithNames);
        batch.BatchCommands.Add(advance);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        await reader.NextResultAsync(cancellationToken);
        var advanced = new List<AdvancedReceipt>();
        while (await reader.ReadAsync(cancellationToken))
        {
            advanced.Add(new AdvancedReceipt(
                new StoredReceipt(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetInt64(4),
                    reader.GetInt64(5)),
                await reader.GetFieldValueAsync<Guid[]>(6, cancellationToken),
                reader.GetBoolean(7)));
        }

        // Errors of the commit come here.
        await reader.NextResultAsync(cancellationToken);
        return advanced;
    }

    public async Task<KnownReceipts?> ReadAsync(
        Guid conversationId, Guid workspaceId, Guid readerId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Read);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("reader", readerId);
        command.Parameters.AddWithValue("largest", LargestGroupWithNames);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        var hasAccess = false;
        var isCounted = false;
        var members = new List<MemberPointers>();
        while (await rows.ReadAsync(cancellationToken))
        {
            hasAccess = true;
            isCounted = rows.GetBoolean(0);
            if (!await rows.IsDBNullAsync(1, cancellationToken))
            {
                members.Add(new MemberPointers(rows.GetGuid(1), rows.GetInt64(2), rows.GetInt64(3)));
            }
        }

        return hasAccess ? new KnownReceipts(members, isCounted) : null;
    }

    public async Task<MessageRecipients?> ReadMessageAsync(
        Guid conversationId, Guid workspaceId, Guid readerId, Guid messageId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(ReadMessage);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("reader", readerId);
        command.Parameters.AddWithValue("message", messageId);
        command.Parameters.AddWithValue("largest", LargestGroupWithNames);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        bool? isCounted = null;
        var (delivered, read) = (new List<Guid>(), new List<Guid>());
        while (await rows.ReadAsync(cancellationToken))
        {
            isCounted = rows.GetBoolean(0);
            if (await rows.IsDBNullAsync(1, cancellationToken))
            {
                continue;
            }

            delivered.Add(rows.GetGuid(1));
            if (rows.GetBoolean(2))
            {
                read.Add(rows.GetGuid(1));
            }
        }

        return isCounted is { } counted ? new MessageRecipients(delivered, read, counted) : null;
    }

    public async Task<IReadOnlyList<ReceiptCount>> CountAsync(
        Guid conversationId, long afterSeq, int limit, Guid? authorId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Count);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("after", afterSeq);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.AddWithValue("author", NpgsqlDbType.Uuid, (object?)authorId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var counts = new List<ReceiptCount>();
        while (await reader.ReadAsync(cancellationToken))
        {
            counts.Add(new ReceiptCount(
                reader.GetGuid(0), reader.GetInt64(1), reader.GetInt32(2), reader.GetInt32(3)));
        }

        return counts;
    }
}
