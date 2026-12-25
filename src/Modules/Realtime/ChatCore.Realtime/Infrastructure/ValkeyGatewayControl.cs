using System.Diagnostics;
using ChatCore.Platform.Realtime;
using ChatCore.Realtime.Application.Ports;
using StackExchange.Redis;

namespace ChatCore.Realtime.Infrastructure;

/// <summary>Writes to the same streams as the fan-out (ADR-0005), where the gateways read without delay.</summary>
internal sealed class ValkeyGatewayControl(IConnectionMultiplexer valkey) : IGatewayControl
{
    public async Task CloseSessionAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var database = valkey.GetDatabase();
        var gateways = await database.SetMembersAsync(GatewayKeys.SessionGateways(sessionId))
            .WaitAsync(cancellationToken);
        await Task.WhenAll(gateways.Select(gateway =>
            // NOMKSTREAM: the stream belongs to the gateway. When it is gone, so is the gateway.
            database.ExecuteAsync(
                "XADD", (RedisKey)GatewayKeys.Stream(Guid.Parse(gateway.ToString())),
                "NOMKSTREAM", "MAXLEN", "~", GatewayKeys.MaxStreamLength, "*",
                GatewayKeys.ControlField, GatewayKeys.CloseSession,
                GatewayKeys.SessionField, sessionId.ToString(),
                GatewayKeys.TraceParentField, Activity.Current?.Id ?? "")))
            .WaitAsync(cancellationToken);
    }
}
