using System.Globalization;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Domain;
using StackExchange.Redis;

namespace ChatCore.Presence.Infrastructure;

/// <summary>
/// <c>presence:active:{user}</c> (data-model §4): a hash with the time of each device, in Unix milliseconds by the clock of
/// the gateway. Each device expires for itself, so one that is not used any more does not stay because of another one.
/// </summary>
internal sealed class ValkeyActivityStore(IConnectionMultiplexer valkey) : IActivityStore
{
    // Two gateways can write about one device: the one it has left may be late.
    private static readonly string _save = $"""
        if tonumber(ARGV[2]) > tonumber(redis.call('HGET', KEYS[1], ARGV[1]) or 0) then
          redis.call('HSET', KEYS[1], ARGV[1], ARGV[2])
          redis.call('HPEXPIRE', KEYS[1], {((long)PresenceRules.ActivityLifetime.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)}, 'FIELDS', 1, ARGV[1])
        end
        """;

    public Task SaveAsync(IReadOnlyCollection<VisiblePage> pages)
    {
        var database = valkey.GetDatabase();
        return Task.WhenAll(pages.Select(page => database.ScriptEvaluateAsync(
            _save, [Key(page.UserId)], [page.DeviceId.ToString(), page.At.ToUnixTimeMilliseconds()])));
    }

    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadLatestAsync(IReadOnlyCollection<Guid> userIds)
    {
        var database = valkey.GetDatabase();
        var latest = await Task.WhenAll(userIds.Distinct().Select(async user =>
            (User: user, Times: await database.HashValuesAsync(Key(user)))));
        return latest.Where(each => each.Times.Length > 0).ToDictionary(
            each => each.User,
            each => DateTimeOffset.FromUnixTimeMilliseconds(each.Times.Max(time => (long)time)));
    }

    private static RedisKey Key(Guid user) => $"presence:active:{user}";
}
