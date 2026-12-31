using System.Globalization;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Domain;
using StackExchange.Redis;

namespace ChatCore.Presence.Infrastructure;

/// <summary>
/// The keys are in data-model §4. Each operation is one script, so nothing can happen between looking and writing. The
/// clock is that of the calling process, as for the routes (FM-09), in Unix milliseconds.
/// </summary>
internal sealed class ValkeyPresenceStore(IConnectionMultiplexer valkey) : IPresenceStore
{
    private const int SweepSize = 100;
    private const string Unsaved = "presence:unsaved";

    // Assumption: long enough for people who were here lately. Whoever stays away longer is found in PostgreSQL.
    public static readonly TimeSpan StateLifetime = TimeSpan.FromDays(7);

    // presence:{user}        the connections, each with the time at which it ends
    // presence:state:{user}  status and at: what others were told, and when; last: "last seen" as told with offline;
    //                        seen: the last sign of life; saved: when that was handed over for PostgreSQL;
    //                        hides: while the person hides, so that nobody can learn later when they were here
    // presence:due           the people, each with the time at which to look at them again
    private static readonly string _settle = $$"""
        local function settle(user, now)
          local connections, key = 'presence:' .. user, 'presence:state:' .. user
          redis.call('ZREMRANGEBYSCORE', connections, '-inf', now)
          local first = redis.call('ZRANGE', connections, 0, 0, 'WITHSCORES')
          local due = first[2]
          local status = due and 'online' or 'offline'
          local state = redis.call('HMGET', key, 'status', 'at', 'seen', 'hides')
          local changed = 0
          if status ~= (state[1] or 'offline') then
            local free = tonumber(state[2] or 0) + {{Milliseconds(PresenceRules.PauseBetweenChanges)}}
            if now < free then
              due = free
            else
              redis.call('HSET', key, 'status', status, 'at', now)
              if state[4] then
                redis.call('HDEL', key, 'last')
              elseif status == 'offline' and state[3] then
                redis.call('HSET', key, 'last', state[3])
                redis.call('HSET', '{{Unsaved}}', user, state[3])
              end
              if redis.call('GET', 'presence:hidden:' .. user) ~= '1' then
                redis.call('PUBLISH', 'ch:presence:' .. user, '')
              end
              changed = 1
            end
          end
          if due then
            redis.call('ZADD', 'presence:due', due, user)
          else
            redis.call('ZREM', 'presence:due', user)
          end
          return changed
        end

        """;

    private static readonly string _see = _settle + $$"""
        local user, connection, now = ARGV[1], ARGV[2], tonumber(ARGV[3])
        local connections, key = 'presence:' .. user, 'presence:state:' .. user
        redis.call('ZADD', connections, now + {{Milliseconds(PresenceRules.ConnectionLifetime)}}, connection)
        redis.call('PEXPIRE', connections, {{Milliseconds(PresenceRules.ConnectionLifetime)}})
        redis.call('HSET', key, 'seen', now)
        redis.call('PEXPIRE', key, {{Milliseconds(StateLifetime)}})
        if redis.call('HEXISTS', key, 'hides') == 0 and now - tonumber(redis.call('HGET', key, 'saved') or 0) >= {{Milliseconds(PresenceRules.SaveInterval)}} then
          redis.call('HSET', key, 'saved', now)
          redis.call('HSET', '{{Unsaved}}', user, now)
        end
        return settle(user, now)
        """;

    // One that has ended already stays as it is: others may have been told when this person was last seen.
    private static readonly string _close = _settle + $$"""
        local user, connection, now = ARGV[1], ARGV[2], tonumber(ARGV[3])
        local connections = 'presence:' .. user
        local ends = tonumber(redis.call('ZSCORE', connections, connection) or 0)
        if ends > now then
          redis.call('ZADD', connections, math.min(ends, now + {{Milliseconds(PresenceRules.Grace)}}), connection)
          redis.call('HSET', 'presence:state:' .. user, 'seen', now)
          settle(user, now)
        end
        """;

    private static readonly string _sweep = _settle + $$"""
        local now, changes = tonumber(ARGV[1]), 0
        local users = redis.call('ZRANGEBYSCORE', 'presence:due', '-inf', now, 'LIMIT', 0, {{SweepSize}})
        for _, user in ipairs(users) do
          changes = changes + settle(user, now)
        end
        return {changes, #users, redis.call('ZRANGE', 'presence:due', 0, 0, 'WITHSCORES')[2]}
        """;

    private const string RemoveUnsaved = """
        for i = 1, #ARGV, 2 do
          if redis.call('HGET', KEYS[1], ARGV[i]) == ARGV[i + 1] then
            redis.call('HDEL', KEYS[1], ARGV[i])
          end
        end
        """;

    public async Task<bool> SeeAsync(Guid userId, Guid connectionId, DateTimeOffset now) =>
        (bool)await RunAsync(_see, userId.ToString(), connectionId.ToString(), now.ToUnixTimeMilliseconds());

    public Task CloseAsync(Guid userId, Guid connectionId, DateTimeOffset now) =>
        RunAsync(_close, userId.ToString(), connectionId.ToString(), now.ToUnixTimeMilliseconds());

    public async Task<Sweep> SettleDueAsync(DateTimeOffset now)
    {
        var reply = (RedisResult[])(await RunAsync(_sweep, now.ToUnixTimeMilliseconds()))!;
        return new Sweep(
            (int)reply[0],
            (int)reply[1] < SweepSize,
            // Lua ends a list at the first empty value.
            reply.Length > 2 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(double)reply[2]) : null);
    }

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadUnsavedAsync(int count) =>
        (await valkey.GetDatabase().HashRandomFieldsWithValuesAsync(Unsaved, count)).ToDictionary(
            entry => Guid.Parse(entry.Name.ToString()),
            entry => DateTimeOffset.FromUnixTimeMilliseconds((long)entry.Value));

    public Task RemoveUnsavedAsync(IReadOnlyDictionary<Guid, DateTimeOffset> saved) =>
        valkey.GetDatabase().ScriptEvaluateAsync(
            RemoveUnsaved,
            [Unsaved],
            [.. saved.SelectMany(each => new RedisValue[] { each.Key.ToString(), each.Value.ToUnixTimeMilliseconds() })]);

    private Task<RedisResult> RunAsync(string script, params RedisValue[] arguments) =>
        valkey.GetDatabase().ScriptEvaluateAsync(script, values: arguments);

    private static string Milliseconds(TimeSpan time) =>
        ((long)time.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
}
