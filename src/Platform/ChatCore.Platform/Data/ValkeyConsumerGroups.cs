using StackExchange.Redis;

namespace ChatCore.Platform.Data;

public static class ValkeyConsumerGroups
{
    /// <summary>
    /// Creates a consumer group that reads the stream from its beginning, and the stream, unless they exist. Looks first,
    /// because Valkey refuses to create a group while its memory is full, also one that exists. A worker that starts then
    /// would never handle what is waiting, and that is what makes room again.
    /// </summary>
    public static async Task EnsureConsumerGroupAsync(this IDatabase database, RedisKey stream, string group)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (await database.KeyExistsAsync(stream)
            && (await database.StreamGroupInfoAsync(stream)).Any(existing => existing.Name == group))
        {
            return;
        }

        try
        {
            await database.StreamCreateConsumerGroupAsync(stream, group, "0-0", createStream: true);
        }
        catch (RedisServerException exception) when (
            exception.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
        {
            // Another worker has just created it.
        }
    }
}
