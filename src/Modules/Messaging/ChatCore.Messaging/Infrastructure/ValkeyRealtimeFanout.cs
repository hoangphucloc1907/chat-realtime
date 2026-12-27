using System.Diagnostics;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Realtime;
using StackExchange.Redis;

namespace ChatCore.Messaging.Infrastructure;

/// <summary>Per-gateway streams: one XADD per gateway and frame, not one per device (ADR-0005 §2).</summary>
internal sealed class ValkeyRealtimeFanout(IConnectionMultiplexer valkey, MessageStoreMetrics metrics, TimeProvider time) : IRealtimeFanout
{
    public async Task PublishAsync(
        IReadOnlyCollection<Delivery> deliveries, DateTimeOffset receivedAt, CancellationToken cancellationToken)
    {
        var database = valkey.GetDatabase();
        // The commands of one step are sent together, without waiting for each answer (CG-56).
        var targets = (await Task.WhenAll(deliveries.Select(FindTargetsAsync)).WaitAsync(cancellationToken))
            .SelectMany(group => group)
            .ToArray();
        var gateways = targets.Select(target => target.GatewayId).Distinct().ToArray();
        var alive = await Task.WhenAll(gateways.Select(gateway => database.KeyExistsAsync(GatewayKeys.Alive(gateway))))
            .WaitAsync(cancellationToken);
        var living = gateways.Where((_, index) => alive[index]).ToHashSet();

        var entries = targets.Where(target => living.Contains(target.GatewayId)).ToArray();
        await Task.WhenAll(entries.Select(target =>
            // NOMKSTREAM: the stream belongs to the gateway. When it is gone, so is the gateway.
            database.ExecuteAsync(
                "XADD", (RedisKey)GatewayKeys.Stream(target.GatewayId),
                "NOMKSTREAM", "MAXLEN", "~", GatewayKeys.MaxStreamLength, "*",
                GatewayKeys.TargetsField, string.Join(',', target.DeviceIds),
                GatewayKeys.PayloadField, (RedisValue)target.Frame,
                GatewayKeys.TraceParentField, Activity.Current?.Id ?? "",
                GatewayKeys.ReceivedAtField, receivedAt == default ? "" : receivedAt.ToUnixTimeMilliseconds())))
            .WaitAsync(cancellationToken);
        metrics.CountEntries(entries.Length, living.Count);
        return;

        async Task<IEnumerable<Target>> FindTargetsAsync(Delivery delivery)
        {
            var now = time.GetUtcNow();
            var routes = await Task.WhenAll(
                delivery.UserIds.Select(user => database.HashGetAllAsync(GatewayKeys.Routes(user))));
            return
                from entry in routes.SelectMany(devices => devices)
                let route = Route.Parse(entry.Value)
                where route is not null && route.Value.ExpiresAt > now
                let device = Guid.Parse(entry.Name.ToString())
                where device != delivery.ExceptDeviceId
                group device by route.Value.GatewayId into devices
                select new Target(devices.Key, [.. devices], delivery.Frame);
        }
    }

    public Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
        valkey.GetDatabase()
            .StringSetAsync(GatewayKeys.FanoutDone(conversationId, seq), "1", GatewayKeys.FanoutDoneLifetime)
            .WaitAsync(cancellationToken);

    public Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
        valkey.GetDatabase().KeyExistsAsync(GatewayKeys.FanoutDone(conversationId, seq)).WaitAsync(cancellationToken);

    private sealed record Target(Guid GatewayId, IReadOnlyList<Guid> DeviceIds, ReadOnlyMemory<byte> Frame);
}
