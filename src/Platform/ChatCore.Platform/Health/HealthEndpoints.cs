using ChatCore.Platform.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace ChatCore.Platform.Health;

/// <summary>
/// <c>/health/live</c>: the process answers. <c>/health/ready</c>: the role can do its work, so Traefik may route to it.
/// Traefik does not publish these paths.
/// </summary>
internal static class HealthEndpoints
{
    public const string Prefix = "/health";
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(2);

    public static void AddRoleHealthChecks(this IServiceCollection services, AppRole role)
    {
        var checks = services.AddHealthChecks();
        if (role is not AppRole.Gateway)
        {
            checks.AddCheck<PostgreSqlHealthCheck>("postgresql", HealthStatus.Unhealthy, [], _timeout);
        }

        // Without Valkey the gateway can do nothing, while sending and reading over REST still work (FM-13, NFR-015).
        var withoutValkey = role is AppRole.Gateway ? HealthStatus.Unhealthy : HealthStatus.Degraded;
        checks.AddCheck<ValkeyHealthCheck>("valkey", withoutValkey, [], _timeout);
    }

    public static void MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks($"{Prefix}/live", new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = WriteAsync,
        }).AllowAnonymous();
        endpoints.MapHealthChecks($"{Prefix}/ready", new HealthCheckOptions { ResponseWriter = WriteAsync })
            .AllowAnonymous();
    }

    /// <summary>Names and states only: exception texts contain host names.</summary>
    private static Task WriteAsync(HttpContext context, HealthReport report) =>
        context.Response.WriteAsJsonAsync(
            new
            {
                status = report.Status.ToString(),
                checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString()),
            },
            context.RequestAborted);
}
