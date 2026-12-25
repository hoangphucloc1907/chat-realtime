using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using Npgsql;
using StackExchange.Redis;

namespace ChatCore.Messaging.Infrastructure;

/// <summary>
/// The current members of a conversation in Valkey, together with the version of the list (ADR-0005 §2). Every transaction
/// that lets somebody in or out raises the version while it holds the row of the conversation, and a message gets its seq
/// under the same lock. So the list of the version a message was stored with is exactly the list of its recipients, however
/// old the entry is, and any other list is never used: somebody who was removed gets nothing afterwards (RV-006).
/// </summary>
internal sealed class CachedRecipients(
    NpgsqlDataSource dataSource, IConnectionMultiplexer valkey, MessageStoreMetrics metrics) : IRecipients
{
    private static readonly RedisValue[] _fields = ["version", "members"];
    private static readonly TimeSpan _lifetime = TimeSpan.FromHours(1);

    // One statement, so the version and the members are of the same moment.
    private const string Read = """
        SELECT c.membership_version, m.user_id, m.left_at_seq IS NULL,
               m.joined_at_seq < @seq AND (m.left_at_seq IS NULL OR @seq <= m.left_at_seq)
          FROM messaging.conversations c JOIN messaging.conversation_members m ON m.conversation_id = c.id
         WHERE c.id = @conversation AND (m.left_at_seq IS NULL OR @seq <= m.left_at_seq)
        """;

    public async Task<IReadOnlyList<Guid>> FindAsync(
        Guid conversationId, long seq, long? membershipVersion, CancellationToken cancellationToken)
    {
        var database = valkey.GetDatabase();
        RedisKey key = $"conv:members:{conversationId}";
        if (membershipVersion is { } version)
        {
            var entry = await database.HashGetAsync(key, _fields).WaitAsync(cancellationToken);
            if (entry[0] == version)
            {
                metrics.CountMemberList("cache");
                return JsonSerializer.Deserialize<Guid[]>((string)entry[1]!)!;
            }
        }

        metrics.CountMemberList("database");
        var (current, members, recipients) = await ReadAsync(conversationId, seq, cancellationToken);
        if (members.Count > 0)
        {
            // A slower reader may put an older list over a newer one. The next message then reads it again.
            var write = database.CreateTransaction();
            _ = write.HashSetAsync(
                key, [new("version", current), new("members", JsonSerializer.Serialize(members))]);
            _ = write.KeyExpireAsync(key, _lifetime);
            await write.ExecuteAsync().WaitAsync(cancellationToken);
        }

        return recipients;
    }

    private async Task<(long Version, List<Guid> Members, List<Guid> Recipients)> ReadAsync(
        Guid conversationId, long seq, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Read);
        command.Parameters.AddWithValue("conversation", conversationId);
        command.Parameters.AddWithValue("seq", seq);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var (version, members, recipients) = (0L, new List<Guid>(), new List<Guid>());
        while (await reader.ReadAsync(cancellationToken))
        {
            version = reader.GetInt64(0);
            var person = reader.GetGuid(1);
            if (reader.GetBoolean(2))
            {
                members.Add(person);
            }

            if (reader.GetBoolean(3))
            {
                recipients.Add(person);
            }
        }

        return (version, members, recipients);
    }
}
