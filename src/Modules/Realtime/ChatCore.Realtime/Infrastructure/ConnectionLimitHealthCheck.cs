using ChatCore.Realtime.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ChatCore.Realtime.Infrastructure;

/// <summary>
/// Not ready above 90% of the connections (realtime-protocol §12, FM-05): the proxy sends new ones to other gateways, and
/// those that are open stay.
/// </summary>
internal sealed class ConnectionLimitHealthCheck(LocalConnections connections, GatewayOptions options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(connections.Total > options.MaxConnections * 0.9
            ? HealthCheckResult.Unhealthy("Too many connections")
            : HealthCheckResult.Healthy());
}
