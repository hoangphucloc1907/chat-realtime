using System.Text.Json;
using ChatCore.Messaging.Contracts;
using Npgsql;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlUnreadMessages(NpgsqlDataSource dataSource) : IUnreadMessages
{
    // For each question at most 300 messages from the end, by primary key: somebody may have been away for months.
    private const string Find = """
        WITH asked AS (
          SELECT * FROM unnest(@users, @conversations, @after, @before) AS each (user_id, conversation_id, after_seq, before)
        )
        SELECT a.user_id, a.conversation_id, c.workspace_id, c.kind = 'group', c.title,
               coalesce(m.muted_until > clock_timestamp(), false),
               greatest(0, c.last_seq - greatest(m.last_read_seq, m.joined_at_seq)),
               r.newest, coalesce(r.last_before, 0), r.first_after, r.count,
               n.sender_id, n.type, n.content, n.fallback, n.created_at
          FROM asked a
          JOIN messaging.conversation_members m
            ON m.conversation_id = a.conversation_id AND m.user_id = a.user_id
           AND m.left_at_seq IS NULL AND m.request_state NOT IN ('pending', 'declined')
          JOIN messaging.conversations c ON c.id = a.conversation_id AND c.status = 'active'
          CROSS JOIN LATERAL (
            SELECT max(seq) AS newest,
                   max(seq) FILTER (WHERE created_at <= a.before) AS last_before,
                   min(created_at) FILTER (WHERE created_at > a.before) AS first_after,
                   count(*)::int AS count
              FROM (
                SELECT seq, created_at, sender_id, type, deleted_at
                  FROM messaging.messages
                 WHERE conversation_id = a.conversation_id
                   AND seq > greatest(a.after_seq, m.last_read_seq, m.joined_at_seq)
                 ORDER BY seq DESC LIMIT 300) recent
             WHERE created_at > @since AND sender_id <> a.user_id AND deleted_at IS NULL AND type NOT LIKE 'system.%'
          ) r
          LEFT JOIN messaging.messages n ON n.conversation_id = a.conversation_id AND n.seq = r.newest
        """;

    public async Task<IReadOnlyDictionary<(Guid UserId, Guid ConversationId), UnreadState>> FindAsync(
        IReadOnlyCollection<UnreadQuestion> questions,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Find);
        command.Parameters.AddWithValue("users", questions.Select(question => question.UserId).ToArray());
        command.Parameters.AddWithValue("conversations", questions.Select(question => question.ConversationId).ToArray());
        command.Parameters.AddWithValue("after", questions.Select(question => question.AfterSeq).ToArray());
        command.Parameters.AddWithValue("since", since.UtcDateTime);
        command.Parameters.AddWithValue("before", questions.Select(question => question.Before.UtcDateTime).ToArray());
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        var found = new Dictionary<(Guid, Guid), UnreadState>();
        while (await row.ReadAsync(cancellationToken))
        {
            found.Add((row.GetGuid(0), row.GetGuid(1)), ToState(row));
        }

        return found;
    }

    private static UnreadState ToState(NpgsqlDataReader row) => new(
        row.GetGuid(2),
        row.GetBoolean(3),
        row.IsDBNull(4) ? null : row.GetString(4),
        row.GetBoolean(5),
        row.GetInt64(6),
        row.IsDBNull(7) ? null : ToMessage(row),
        row.GetInt64(8),
        row.IsDBNull(9) ? null : new DateTimeOffset(row.GetDateTime(9)),
        row.GetInt32(10));

    private static UnreadMessage ToMessage(NpgsqlDataReader row) => new(
        row.GetInt64(7),
        row.GetGuid(11),
        row.GetString(12),
        JsonSerializer.Deserialize<JsonElement>(row.GetString(13)),
        row.IsDBNull(14) ? "" : row.GetString(14),
        new DateTimeOffset(row.GetDateTime(15)));
}
