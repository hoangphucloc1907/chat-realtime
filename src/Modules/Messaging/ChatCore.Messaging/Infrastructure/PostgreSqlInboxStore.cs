using ChatCore.Messaging.Application.Ports;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlInboxStore(NpgsqlDataSource dataSource) : IInboxStore
{
    // A former member sees the state of the moment of leaving (BR-008): visible_seq, activity, name and picture stop there.
    //
    // A group always has a name, so without a left_title nothing was recorded: an api of the release before
    // 0010_former_members.sql has removed the person. The current name is the right one until STORY-0206, which fills the
    // rest and removes this case (data-model §7).
    private const string Memberships = """
        SELECT c.id, c.kind,
               CASE WHEN m.left_at_seq IS NULL OR m.left_title IS NULL THEN c.title ELSE m.left_title END AS title,
               CASE WHEN m.left_at_seq IS NULL OR m.left_title IS NULL THEN c.avatar_attachment_id
                    ELSE m.left_avatar_attachment_id END AS avatar_attachment_id,
               c.status, c.member_count, c.last_seq, c.last_mod_seq,
               c.membership_version, m.role, m.member_type, m.joined_at_seq, m.left_at_seq, m.last_read_seq,
               m.last_delivered_seq, m.muted_until, m.pinned_at, m.archived_at, m.request_state, m.user_id,
               m.settings_version,
               LEAST(c.last_seq, m.left_at_seq) AS visible_seq,
               LEAST(c.last_activity_at, m.left_at) AS activity,
               m.pinned_at IS NOT NULL AS is_pinned
          FROM messaging.conversation_members m JOIN messaging.conversations c ON c.id = m.conversation_id
        """;

    // From a table "page" with the columns above. The last message and the other person of a 1-1 conversation (INV-15) are
    // lookups by primary key for each row. The CASE keeps the second one away from groups; a join would read all their
    // members and then drop them.
    private const string SelectEntries = """
        SELECT p.id, p.kind, p.title, p.avatar_attachment_id, p.status, p.member_count, p.last_seq, p.last_mod_seq,
               p.membership_version, p.role, p.member_type, p.joined_at_seq, p.left_at_seq, p.last_read_seq,
               p.last_delivered_seq, p.muted_until, p.pinned_at, p.archived_at, p.request_state, p.activity,
               l.id, l.seq, l.mod_seq, l.sender_id, l.client_msg_id, l.type, l.content, l.fallback, l.metadata,
               l.created_at, l.edited_at, l.deleted_at, p.user_id,
               CASE WHEN p.kind = 'direct' THEN (
                 SELECT other.user_id FROM messaging.conversation_members other
                  WHERE other.conversation_id = p.id AND other.user_id <> p.user_id LIMIT 1) END,
               p.settings_version
          FROM page p
          LEFT JOIN messaging.messages l
            ON l.conversation_id = p.id AND l.seq = p.visible_seq AND p.visible_seq > p.joined_at_seq
        """;

    private const int UserIdColumn = 32;
    private const int PeerIdColumn = 33;
    private const int SettingsVersionColumn = 34;

    // Starts from the memberships of the user (members_user_idx), which are read completely for every page.
    //
    // A new message will bring a conversation back by clearing archived_at (BR-030, STORY-0207).
    private const string Read = $"""
        WITH mine AS (
          {Memberships}
           WHERE m.user_id = @user AND c.workspace_id = @workspace AND c.status = 'active'
        ), listed AS (
          SELECT *, CASE
                      WHEN request_state = 'pending' THEN 'requests'
                      WHEN request_state = 'declined' THEN 'none'
                      WHEN archived_at IS NOT NULL THEN 'archived'
                      ELSE 'main'
                    END AS list
            FROM mine
        ), page AS (
          SELECT * FROM listed
           WHERE list = @list
             AND (@after_id IS NULL OR (is_pinned, activity, id) < (@after_pinned, @after_activity, @after_id))
           ORDER BY is_pinned DESC, activity DESC, id DESC
           LIMIT @limit
        )
        {SelectEntries}
         ORDER BY p.is_pinned DESC, p.activity DESC, p.id DESC
        """;

    private const string Find = $"""
        WITH page AS (
          {Memberships}
           WHERE m.conversation_id = @conversation AND m.user_id = ANY(@users) AND c.status = 'active'
        )
        {SelectEntries}
        """;

    public async Task<IReadOnlyList<InboxEntry>> ReadAsync(
        Guid workspaceId,
        Guid userId,
        InboxFilter filter,
        InboxPosition? after,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Read);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("list", filter switch
        {
            InboxFilter.Main => "main",
            InboxFilter.Archived => "archived",
            InboxFilter.Requests => "requests",
            _ => throw new ArgumentOutOfRangeException(nameof(filter)),
        });
        command.Parameters.AddWithValue(
            "after_pinned", NpgsqlDbType.Boolean, (object?)after?.IsPinned ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "after_activity", NpgsqlDbType.TimestampTz, (object?)after?.Activity.UtcDateTime ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "after_id", NpgsqlDbType.Uuid, (object?)after?.ConversationId ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var entries = new List<InboxEntry>();
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(ToEntry(reader));
        }

        return entries;
    }

    public async Task<IReadOnlyDictionary<Guid, InboxEntry>> FindAsync(
        Guid conversationId, IReadOnlyList<Guid> userIds, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Find);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("users", userIds);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var entries = new Dictionary<Guid, InboxEntry>();
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(reader.GetGuid(UserIdColumn), ToEntry(reader));
        }

        return entries;
    }

    private static InboxEntry ToEntry(NpgsqlDataReader row) => new(
        row.GetGuid(0),
        row.GetString(1),
        row.IsDBNull(2) ? null : row.GetString(2),
        row.IsDBNull(3) ? null : row.GetGuid(3),
        row.GetString(4),
        row.GetInt32(5),
        row.GetInt64(6),
        row.GetInt64(7),
        row.GetInt64(8),
        row.GetString(9),
        row.GetString(10),
        row.GetInt64(11),
        row.IsDBNull(12) ? null : row.GetInt64(12),
        row.GetInt64(13),
        row.GetInt64(14),
        row.IsDBNull(15) ? null : row.GetDateTime(15),
        row.IsDBNull(16) ? null : row.GetDateTime(16),
        row.IsDBNull(17) ? null : row.GetDateTime(17),
        row.GetString(18),
        new InboxPosition(!row.IsDBNull(16), new DateTimeOffset(row.GetDateTime(19)), row.GetGuid(0)),
        row.IsDBNull(20) ? null : MessageRow.Read(row, row.GetGuid(0), firstColumn: 20),
        row.IsDBNull(PeerIdColumn) ? null : row.GetGuid(PeerIdColumn),
        row.GetInt64(SettingsVersionColumn));
}
