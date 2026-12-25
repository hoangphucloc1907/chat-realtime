using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using StackExchange.Redis;

namespace ChatCore.Realtime.Infrastructure;

internal sealed class ValkeyConnectionRegistry(IConnectionMultiplexer valkey, GatewayIdentity gateway, TimeProvider time)
    : IConnectionRegistry
{
    private static readonly TimeSpan _routeLifetime = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan _aliveLifetime = TimeSpan.FromSeconds(30);

    // The stream of a gateway that died disappears without a cleanup job (ADR-0005 §8: after 10 minutes).
    private static readonly TimeSpan _streamLifetime = TimeSpan.FromMinutes(10);

    // Extends the route unless it points to another gateway. A missing one is written again: it expired, or Valkey lost it.
    private const string RefreshRoute = """
        local route = redis.call('HGET', KEYS[1], ARGV[1])
        if route and string.sub(route, 1, #ARGV[3]) ~= ARGV[3] then
          return 0
        end
        redis.call('HSET', KEYS[1], ARGV[1], ARGV[2])
        redis.call('EXPIRE', KEYS[1], ARGV[4])
        return 1
        """;

    // Only the entry of this connection, because a newer one of the same device may have replaced it.
    private const string RemoveRoute = """
        local route = redis.call('HGET', KEYS[1], ARGV[1])
        if route and string.sub(route, 1, #ARGV[2]) == ARGV[2] then
          return redis.call('HDEL', KEYS[1], ARGV[1])
        end
        return 0
        """;

    // The gateway creates its stream itself (the group is only a way to create an empty one), and senders never do. So
    // every stream has an expiry, and a sender that is a moment late cannot bring back the stream of a stopped gateway.
    private const string Announce = """
        redis.call('SET', KEYS[1], '1', 'EX', ARGV[1])
        if redis.call('EXISTS', KEYS[2]) == 0 then
          redis.call('XGROUP', 'CREATE', KEYS[2], 'created', '0', 'MKSTREAM')
        end
        return redis.call('EXPIRE', KEYS[2], ARGV[2])
        """;

    public Task RegisterAsync(Guid userId, Guid deviceId, Guid connectionId)
    {
        var database = valkey.GetDatabase();
        var key = GatewayKeys.Routes(userId);
        return Task.WhenAll(
            database.HashSetAsync(key, deviceId.ToString(), CreateRoute(connectionId)),
            database.KeyExpireAsync(key, _routeLifetime));
    }

    public async Task<bool> RefreshAsync(Guid userId, Guid deviceId, Guid connectionId) =>
        (bool)await valkey.GetDatabase().ScriptEvaluateAsync(
            RefreshRoute,
            [GatewayKeys.Routes(userId)],
            [deviceId.ToString(), CreateRoute(connectionId), $"{gateway.Id}|", (int)_routeLifetime.TotalSeconds]);

    public Task RemoveAsync(Guid userId, Guid deviceId, Guid connectionId) =>
        valkey.GetDatabase().ScriptEvaluateAsync(
            RemoveRoute, [GatewayKeys.Routes(userId)], [deviceId.ToString(), $"{gateway.Id}|{connectionId}|"]);

    public Task RegisterSessionAsync(Guid sessionId)
    {
        var database = valkey.GetDatabase();
        var key = GatewayKeys.SessionGateways(sessionId);
        return Task.WhenAll(
            database.SetAddAsync(key, gateway.Id.ToString()),
            database.KeyExpireAsync(key, _routeLifetime));
    }

    public Task AnnounceAsync() =>
        valkey.GetDatabase().ScriptEvaluateAsync(
            Announce,
            [GatewayKeys.Alive(gateway.Id), GatewayKeys.Stream(gateway.Id)],
            [(int)_aliveLifetime.TotalSeconds, (int)_streamLifetime.TotalSeconds]);

    public Task WithdrawAsync() =>
        valkey.GetDatabase().KeyDeleteAsync([GatewayKeys.Alive(gateway.Id), GatewayKeys.Stream(gateway.Id)]);

    public async Task<int?> GetDataEpochAsync() =>
        (int?)await valkey.GetDatabase().StringGetAsync(GatewayKeys.DataEpoch);

    private string CreateRoute(Guid connectionId) =>
        new Route(gateway.Id, connectionId, time.GetUtcNow() + _routeLifetime).ToString();
}
