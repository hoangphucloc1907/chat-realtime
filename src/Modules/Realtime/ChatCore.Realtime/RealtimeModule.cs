using ChatCore.Platform.Configuration;
using ChatCore.Platform.Identity;
using ChatCore.Realtime.Application;
using ChatCore.Realtime.Application.Ports;
using ChatCore.Realtime.Endpoints;
using ChatCore.Realtime.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatCore.Realtime;

/// <summary>Composition point of the Realtime module in the host (CG-34).</summary>
public static class RealtimeModule
{
    public static IServiceCollection AddRealtimeModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetAppRole() is AppRole.Gateway)
        {
            services.AddOptions<GatewayOptions>()
                .BindConfiguration(GatewayOptions.Section)
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddSingleton(provider => provider.GetRequiredService<IOptions<GatewayOptions>>().Value);
            services.AddSingleton(provider =>
                new GatewayIdentity(UuidV7.Create(provider.GetRequiredService<TimeProvider>())));
            services.AddSingleton<LocalConnections>();
            services.AddSingleton<RealtimeMetrics>();
            services.AddSingleton<ConnectionHandler>();
            services.AddSingleton<IConnectionRegistry, ValkeyConnectionRegistry>();
            services.AddSingleton<IGatewayInbox, ValkeyGatewayInbox>();
            services.AddHostedService<GatewayPresence>();
            services.AddHostedService<InboxDispatcher>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapRealtimeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapRealtime();
        return endpoints;
    }
}
