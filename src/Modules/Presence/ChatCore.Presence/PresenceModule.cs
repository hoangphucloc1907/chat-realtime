using ChatCore.Platform.Configuration;
using ChatCore.Presence.Application;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.Presence;

/// <summary>Composition point of the Presence module in the host (CG-34).</summary>
public static class PresenceModule
{
    public static IServiceCollection AddPresenceModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        // Read at startup: the gateway tells every client in hello_ok whether there is presence.
        var isOn = configuration.GetValue<bool>(PresenceFeature.FlagKey);
        switch (configuration.GetAppRole())
        {
            case AppRole.Gateway when isOn:
                services.AddSingleton<IPresenceStore, ValkeyPresenceStore>();
                services.AddSingleton<PresenceMetrics>();
                services.AddSingleton<PresenceTracker>();
                services.AddSingleton<IPresenceConnections>(provider => provider.GetRequiredService<PresenceTracker>());
                services.AddHostedService(provider => provider.GetRequiredService<PresenceTracker>());
                break;
            case AppRole.Gateway:
                services.AddSingleton<IPresenceConnections, NoPresence>();
                break;
            case AppRole.Worker when isOn:
                services.AddSingleton<IPresenceStore, ValkeyPresenceStore>();
                services.AddSingleton<ILastSeenStore, PostgreSqlLastSeenStore>();
                services.AddHostedService<LastSeenWriter>();
                break;
            default:
                break;
        }

        return services;
    }

    public static IEndpointRouteBuilder MapPresenceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints;
    }
}
