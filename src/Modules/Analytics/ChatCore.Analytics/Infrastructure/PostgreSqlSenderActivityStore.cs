using ChatCore.Analytics.Application.Ports;
using Npgsql;

namespace ChatCore.Analytics.Infrastructure;

/// <summary>Handwritten SQL, because EF Core has no upsert.</summary>
internal sealed class PostgreSqlSenderActivityStore(NpgsqlDataSource dataSource) : ISenderActivityStore
{
    // Only the earliest and the latest time of a day count, so neither copies nor the order of the events matter. The
    // condition saves the write when nothing changes.
    private const string Upsert = """
        INSERT INTO analytics.conversation_senders AS stored
          (day, conversation_id, sender_id, workspace_id, first_sent_at, last_sent_at)
        VALUES ((@sent_at AT TIME ZONE 'UTC')::date, @conversation, @sender, @workspace, @sent_at, @sent_at)
        ON CONFLICT (day, conversation_id, sender_id) DO UPDATE
          SET first_sent_at = least(stored.first_sent_at, excluded.first_sent_at),
              last_sent_at = greatest(stored.last_sent_at, excluded.last_sent_at)
          WHERE excluded.first_sent_at < stored.first_sent_at OR excluded.last_sent_at > stored.last_sent_at
        """;

    public async Task RecordAsync(
        Guid workspaceId, Guid conversationId, Guid senderId, DateTime sentAt, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Upsert);
        command.Parameters.AddWithValue("sent_at", sentAt);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("sender", senderId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
