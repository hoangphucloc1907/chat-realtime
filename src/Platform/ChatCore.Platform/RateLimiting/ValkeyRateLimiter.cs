using System.Text.Json;
using StackExchange.Redis;

namespace ChatCore.Platform.RateLimiting;

/// <summary>
/// Token buckets in Valkey, shared by all processes. A script reads and changes all buckets of a request in one step, and
/// it uses the clock of Valkey: the clocks of the processes differ, and a fast one would refill the buckets for everyone.
/// The idea of using the server's clock comes from redis_rate (github.com/go-redis/redis_rate, v10.0.1, lua.go).
/// </summary>
internal sealed class ValkeyRateLimiter(IConnectionMultiplexer valkey, RateLimitOptions options)
{
    // KEYS: the buckets. ARGV: permits and period in ms of each. Returns the index of the bucket that is empty for the
    // longest time and that time in ms, or 0 and 0. A bucket expires when it would be full again.
    private const string Acquire = """
        local time = redis.call('TIME')
        local now = tonumber(time[1]) * 1000 + tonumber(time[2]) / 1000
        local tokens = {}
        local rejected, wait = 0, 0
        for i, key in ipairs(KEYS) do
          local permits, period = tonumber(ARGV[2 * i - 1]), tonumber(ARGV[2 * i])
          local state = redis.call('HMGET', key, 'tokens', 'at')
          local elapsed = now - (tonumber(state[2]) or now)
          if elapsed < 0 then
            -- The clock was set back. Without this the bucket would not refill before the old time is reached again.
            elapsed = 0
            redis.call('HSET', key, 'at', string.format('%.3f', now))
            redis.call('PEXPIRE', key, period)
          end
          tokens[i] = math.min(permits, (tonumber(state[1]) or permits) + elapsed * permits / period)
          if tokens[i] < 1 then
            local missing = math.ceil((1 - tokens[i]) * period / permits)
            if missing > wait then
              rejected, wait = i, missing
            end
          end
        end
        if rejected > 0 then
          return {rejected, wait}
        end
        for i, key in ipairs(KEYS) do
          redis.call('HSET', key, 'tokens', string.format('%.6f', tokens[i] - 1), 'at', string.format('%.3f', now))
          redis.call('PEXPIRE', key, ARGV[2 * i])
        end
        return {0, 0}
        """;

    // A missing bucket is a full one. The next Acquire cuts what exceeds the limit.
    private const string GiveBack = """
        if redis.call('EXISTS', KEYS[1]) == 1 then
          redis.call('HINCRBYFLOAT', KEYS[1], 'tokens', 1)
        end
        """;

    public async Task<RateLimitDecision> AcquireAsync(IReadOnlyList<RateLimitKey> keys)
    {
        var arguments = new RedisValue[keys.Count * 2];
        for (var index = 0; index < keys.Count; index++)
        {
            var limit = options.For(keys[index].Scope);
            arguments[2 * index] = limit.Permits;
            arguments[(2 * index) + 1] = limit.Seconds * 1000L;
        }

        var reply = await valkey.GetDatabase().ScriptEvaluateAsync(
            Acquire, [.. keys.Select(ToRedisKey)], arguments);
        var rejected = (int)reply[0];
        return rejected == 0
            ? default
            : new RateLimitDecision(keys[rejected - 1].Scope, TimeSpan.FromMilliseconds((long)reply[1]));
    }

    public Task ReturnAsync(RateLimitKey key) =>
        valkey.GetDatabase().ScriptEvaluateAsync(GiveBack, [ToRedisKey(key)]);

    private static RedisKey ToRedisKey(RateLimitKey key) =>
        $"rl:{JsonNamingPolicy.SnakeCaseLower.ConvertName(key.Scope.ToString())}:{key.Id}";
}
