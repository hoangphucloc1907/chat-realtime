using ChatCore.Messaging.Application.Ports;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class PostgreSqlConversationSettingsStore(NpgsqlDataSource dataSource) : IConversationSettingsStore
{
    // Npgsql writes the largest DateTime as 'infinity'.
    private const string Mute = """
        UPDATE messaging.conversation_members m
           SET muted_until = CASE WHEN @for IS NULL THEN @until ELSE clock_timestamp() + @for END,
               settings_version = m.settings_version + 1
          FROM messaging.conversations c
         WHERE c.id = m.conversation_id AND c.id = @conversation AND c.workspace_id = @workspace AND c.status = 'active'
           AND m.user_id = @user AND m.left_at_seq IS NULL
        """;

    public async Task<bool> MuteAsync(
        Guid workspaceId, Guid conversationId, Guid userId, MuteChange change, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Mute);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("workspace", workspaceId);
        command.Parameters.AddWithValue("user", userId);
        command.Parameters.AddWithValue("for", NpgsqlDbType.Interval, (object?)change.For ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "until",
            NpgsqlDbType.TimestampTz,
            change.Until is not { } until ? DBNull.Value
            : until == DateTimeOffset.MaxValue ? DateTime.MaxValue
            : until.UtcDateTime);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }
}
