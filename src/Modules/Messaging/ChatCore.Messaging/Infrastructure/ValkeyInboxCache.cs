using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using StackExchange.Redis;

namespace ChatCore.Messaging.Infrastructure;

internal sealed class ValkeyInboxCache(IConnectionMultiplexer valkey, TimeProvider time) : IInboxCache
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromSeconds(2); // ADR-0009 §7

    // Reading from PostgreSQL takes a few milliseconds, so waiting longer for the cache makes no sense.
    private static readonly TimeSpan _timeout = TimeSpan.FromMilliseconds(100);

    public async Task<JsonElement?> FindAsync(Guid userId, string page, CancellationToken cancellationToken)
    {
        try
        {
            var value = await valkey.GetDatabase().StringGetAsync(ToKey(userId, page))
                .WaitAsync(_timeout, time, cancellationToken);
            if (value.IsNull)
            {
                return null;
            }

            using var document = JsonDocument.Parse((ReadOnlyMemory<byte>)value);
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException)
        {
            return null; // Readiness reports that Valkey is away (FM-13).
        }
    }

    public void Store(Guid userId, string page, JsonElement content)
    {
        try
        {
            valkey.GetDatabase().StringSet(
                ToKey(userId, page), content.GetRawText(), _lifetime, flags: CommandFlags.FireAndForget);
        }
        catch (RedisException)
        {
            // As above.
        }
    }

    // The cursor can be long, so the key contains a hash of the page.
    private static RedisKey ToKey(Guid userId, string page) =>
        $"inbox:cache:{userId}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(page)))}";
}
