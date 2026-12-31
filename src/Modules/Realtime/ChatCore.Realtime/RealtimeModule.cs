using ChatCore.Identity.Contracts;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Realtime;
using ChatCore.Presence.Contracts;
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
                .Validate(
                    options => options.HasValidOrigins,
                    "Gateway__AllowedOrigins must list the origins of the web client, such as https://chat.example, without a path.")
                .Validate(
                    options => options.HasValidMinClientVersion,
                    "Gateway__MinClientVersion must be empty or a version such as 1.4.0.")
                .ValidateOnStart();
            services.AddSingleton(provider => provider.GetRequiredService<IOptions<GatewayOptions>>().Value);
            services.AddHealthChecks().AddCheck<ConnectionLimitHealthCheck>("connections");
            services.AddSingleton(provider =>
                new GatewayIdentity(UuidV7.Create(provider.GetRequiredService<TimeProvider>())));
            services.AddSingleton<LocalConnections>();
            services.AddSingleton<RealtimeMetrics>();
            services.AddSingleton<IStreamLag>(provider => provider.GetRequiredService<RealtimeMetrics>());
            services.AddSingleton<ConnectionHandler>();
            if (configuration.GetValue<bool>(ReceiptCommands.FlagKey))
            {
                services.AddSingleton(new GatewayCapability(GatewayCapability.Receipts));
            }

            if (configuration.GetValue<bool>(PresenceFeature.FlagKey))
            {
                services.AddSingleton(new GatewayCapability(GatewayCapability.Presence));
            }

            services.AddSingleton<IConnectionRegistry, ValkeyConnectionRegistry>();
            services.AddSingleton<IGatewayInbox, ValkeyGatewayInbox>();
            services.AddHostedService<GatewayPresence>();
            services.AddHostedService<InboxDispatcher>();
            services.AddSingleton<SessionGuard>();
            services.AddHostedService(provider => provider.GetRequiredService<SessionGuard>());
        }

        if (configuration.GetAppRole() is AppRole.Worker)
        {
            // No feature flag: the end of a session must always reach its connections.
            services.AddSingleton<IGatewayControl, ValkeyGatewayControl>();
            services.AddSingleton<RealtimeControl>();
            services.AddEventConsumer(
                RealtimeControl.Name,
                provider => provider.GetRequiredService<RealtimeControl>(),
                events => events.On<SessionRevokedV1>(SessionRevokedV1.EventType));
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
