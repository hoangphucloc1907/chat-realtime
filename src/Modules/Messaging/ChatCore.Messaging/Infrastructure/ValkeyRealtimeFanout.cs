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
        // A batch of receipts names the same members again and again.
        var users = deliveries.SelectMany(delivery => delivery.UserIds).Distinct().ToArray();
        // The commands of one step are sent together, without waiting for each answer (CG-56).
        var found = await Task.WhenAll(users.Select(user => database.HashGetAllAsync(GatewayKeys.Routes(user))))
            .WaitAsync(cancellationToken);
        var routes = users.Zip(found).ToDictionary(pair => pair.First, pair => pair.Second);
        var targets = deliveries.SelectMany(FindTargets).ToArray();
        var gateways = targets.Select(target => target.GatewayId).Distinct().ToArray();
        var alive = await Task.WhenAll(gateways.Select(gateway => database.KeyExistsAsync(GatewayKeys.Alive(gateway))))
            .WaitAsync(cancellationToken);
        var living = gateways.Where((_, index) => alive[index]).ToHashSet();

        var entries = targets.Where(target => living.Contains(target.GatewayId)).ToArray();
        await Task.WhenAll(entries.Select(target =>
            // NOMKSTREAM: the stream belongs to the gateway. When it is gone, so is the gateway.
            database.ExecuteAsync(
                "XADD",
                [
                    (RedisKey)GatewayKeys.Stream(target.GatewayId),
                    "NOMKSTREAM", "MAXLEN", "~", GatewayKeys.MaxStreamLength, "*",
                    GatewayKeys.TargetsField, string.Join(',', target.DeviceIds),
                    GatewayKeys.PayloadField, (RedisValue)target.Frame,
                    GatewayKeys.TraceParentField, Activity.Current?.Id ?? "",
                    GatewayKeys.ReceivedAtField, receivedAt == default ? "" : receivedAt.ToUnixTimeMilliseconds(),
                    .. target.Capability is null ? (object[])[] : [GatewayKeys.CapabilityField, target.Capability],
                ])))
            .WaitAsync(cancellationToken);
        metrics.CountEntries(entries.Length, living.Count);
        return;

        IEnumerable<Target> FindTargets(Delivery delivery)
        {
            var now = time.GetUtcNow();
            return
                from entry in delivery.UserIds.SelectMany(user => routes[user])
                let route = Route.Parse(entry.Value)
                where route is not null && route.Value.ExpiresAt > now
                let device = Guid.Parse(entry.Name.ToString())
                where device != delivery.ExceptDeviceId
                group device by route.Value.GatewayId into devices
                select new Target(devices.Key, [.. devices], delivery.Frame, delivery.Capability);
        }
    }

    public Task MarkDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
        valkey.GetDatabase()
            .StringSetAsync(GatewayKeys.FanoutDone(conversationId, seq), "1", GatewayKeys.FanoutDoneLifetime)
            .WaitAsync(cancellationToken);

    public Task<bool> IsDeliveredAsync(Guid conversationId, long seq, CancellationToken cancellationToken) =>
        valkey.GetDatabase().KeyExistsAsync(GatewayKeys.FanoutDone(conversationId, seq)).WaitAsync(cancellationToken);

    private sealed record Target(Guid GatewayId, IReadOnlyList<Guid> DeviceIds, ReadOnlyMemory<byte> Frame, string? Capability);
}
