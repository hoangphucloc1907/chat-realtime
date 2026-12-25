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
        RedisKey key = $"conv:members:{conversationId}";
        if (membershipVersion is { } version
            && await ReadCacheAsync(key, version, cancellationToken) is { } cached)
        {
            metrics.CountMemberList("cache");
            return cached;
        }

        metrics.CountMemberList("database");
        var (current, members, recipients) = await ReadAsync(conversationId, seq, cancellationToken);
        if (members.Count > 0)
        {
            await WriteCacheAsync(key, current, members, cancellationToken);
        }

        return recipients;
    }

    /// <summary>Null when there is no list of this version, or none that can be read.</summary>
    private async Task<IReadOnlyList<Guid>?> ReadCacheAsync(
        RedisKey key, long version, CancellationToken cancellationToken)
    {
        try
        {
            var entry = await valkey.GetDatabase().HashGetAsync(key, _fields).WaitAsync(cancellationToken);
            return entry[0] == version ? JsonSerializer.Deserialize<Guid[]>((string?)entry[1] ?? "null") : null;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException or JsonException)
        {
            return null; // The cache only saves a query; the message is delivered without it.
        }
    }

    private async Task WriteCacheAsync(
        RedisKey key, long version, List<Guid> members, CancellationToken cancellationToken)
    {
        try
        {
            // A slower reader may put an older list over a newer one. The next message then reads it again.
            var write = valkey.GetDatabase().CreateTransaction();
            _ = write.HashSetAsync(key, [new("version", version), new("members", JsonSerializer.Serialize(members))]);
            _ = write.KeyExpireAsync(key, _lifetime);
            await write.ExecuteAsync().WaitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            // See above.
        }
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
