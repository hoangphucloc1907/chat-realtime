using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Identity;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlMessageAttachmentStore(NpgsqlDataSource dataSource)
    : IMessageAttachmentStore, IMessageAccess, IAttachmentReferences
{
    // The lock of the conversation, as for sending: whoever reads mod_seq n finds every change up to n (ADR-0009 §3).
    private const string AllocateModSeq = """
        UPDATE messaging.conversations SET last_mod_seq = last_mod_seq + 1 WHERE id = @conversation RETURNING last_mod_seq
        """;

    private const string Columns = """
        id, seq, mod_seq, sender_id, client_msg_id, type, content, fallback, metadata, created_at, edited_at, deleted_at
        """;

    // From refused or gone there is no way back, so an older answer that comes late cannot bring a file back.
    private const string Change = $$"""
        UPDATE messaging.messages
           SET content = jsonb_set(content, '{0,info}', @info), mod_seq = @mod_seq
         WHERE conversation_id = @conversation AND seq = @seq AND deleted_at IS NULL
           AND content #>> '{0,attachment_id}' = @attachment
           AND content #> '{0,info}' IS DISTINCT FROM @info
           AND content #>> '{0,info,status}' NOT IN ('deleted', 'rejected')
        RETURNING {{Columns}}
        """;

    private const string Find = $$"""
        SELECT {{Columns}} FROM messaging.messages
         WHERE conversation_id = @conversation AND seq = @seq AND deleted_at IS NULL
           AND content #>> '{0,attachment_id}' = @attachment
        """;

    private const string FindReadable = """
        SELECT place.conversation_id, place.seq
          FROM unnest(@conversations, @seqs) AS place (conversation_id, seq)
          JOIN messaging.conversations c ON c.id = place.conversation_id AND c.workspace_id = @workspace AND c.status = 'active'
          JOIN messaging.conversation_members m ON m.conversation_id = c.id AND m.user_id = @reader
          JOIN messaging.messages t ON t.conversation_id = c.id AND t.seq = place.seq
         WHERE place.seq > m.joined_at_seq AND (m.left_at_seq IS NULL OR place.seq <= m.left_at_seq)
           AND t.deleted_at IS NULL
        """;

    // As in the index messages_attachment_idx.
    private const string FindReferences = """
        SELECT DISTINCT ON (content #>> '{0,attachment_id}') content #>> '{0,attachment_id}', conversation_id, seq
          FROM messaging.messages
         WHERE type IN ('media', 'file') AND content #>> '{0,attachment_id}' = ANY(@attachments)
         ORDER BY content #>> '{0,attachment_id}', id
        """;

    public async Task<Message?> SetAttachmentAsync(
        Guid conversationId, long seq, Guid attachmentId, JsonElement info, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            await using var allocate = new NpgsqlCommand(AllocateModSeq, connection, transaction);
            allocate.Parameters.AddWithValue("conversation", conversationId);
            if (await allocate.ExecuteScalarAsync(cancellationToken) is not long modSeq)
            {
                return null;
            }

            await using var change = Command(Change);
            change.Parameters.AddWithValue("info", NpgsqlDbType.Jsonb, info.GetRawText());
            change.Parameters.AddWithValue("mod_seq", modSeq);
            if (await ReadAsync(change) is { } changed)
            {
                await transaction.CommitAsync(CancellationToken.None);
                return changed;
            }

            await transaction.RollbackAsync(cancellationToken); // Gives the number back, so there is no gap.
        }

        await using var find = Command(Find);
        return await ReadAsync(find);

        NpgsqlCommand Command(string sql)
        {
            var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("conversation", conversationId);
            command.Parameters.AddWithValue("seq", seq);
            command.Parameters.AddWithValue("attachment", attachmentId.ToString());
            return command;
        }

        async Task<Message?> ReadAsync(NpgsqlCommand command)
        {
            await using var row = await command.ExecuteReaderAsync(cancellationToken);
            return await row.ReadAsync(cancellationToken) ? MessageRow.Read(row, conversationId) : null;
        }
    }

    public async Task<IReadOnlySet<MessagePlace>> FindReadableAsync(
        Caller reader, IReadOnlyCollection<MessagePlace> places, CancellationToken cancellationToken)
    {
        var readable = new HashSet<MessagePlace>();
        if (places.Count == 0)
        {
            return readable;
        }

        await using var command = dataSource.CreateCommand(FindReadable);
        command.Parameters.AddWithValue("conversations", places.Select(place => place.ConversationId).ToArray());
        command.Parameters.AddWithValue("seqs", places.Select(place => place.Seq).ToArray());
        command.Parameters.AddWithValue("workspace", reader.WorkspaceId);
        command.Parameters.AddWithValue("reader", reader.UserId);
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
        {
            readable.Add(new MessagePlace(rows.GetGuid(0), rows.GetInt64(1)));
        }

        return readable;
    }

    public async Task<IReadOnlyDictionary<Guid, MessagePlace>> FindAsync(
        IReadOnlyCollection<Guid> attachmentIds, CancellationToken cancellationToken)
    {
        var found = new Dictionary<Guid, MessagePlace>();
        if (attachmentIds.Count == 0)
        {
            return found;
        }

        await using var command = dataSource.CreateCommand(FindReferences);
        command.Parameters.AddWithValue("attachments", attachmentIds.Select(id => id.ToString()).ToArray());
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
        {
            found.Add(Guid.Parse(rows.GetString(0)), new MessagePlace(rows.GetGuid(1), rows.GetInt64(2)));
        }

        return found;
    }
}
