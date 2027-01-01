using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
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
        // Whatever the flag says: it is about the notifications of each person, not about what others see.
        switch (configuration.GetAppRole())
        {
            case AppRole.Gateway:
                services.AddSingleton<IActivityStore, ValkeyActivityStore>();
                services.AddSingleton<PageActivity>();
                services.AddSingleton<IPageActivity>(provider => provider.GetRequiredService<PageActivity>());
                services.AddHostedService(provider => provider.GetRequiredService<PageActivity>());
                break;
            case AppRole.Worker:
                services.AddSingleton<IActivityStore, ValkeyActivityStore>();
                services.AddSingleton<IPresenceQuery, PresenceQuery>();
                break;
            default:
                break;
        }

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
                services.AddSingleton<IVisibilityCache, ValkeyVisibilityCache>();
                services.AddSingleton<IEphemeralBus, ValkeyEphemeralBus>();
                services.AddSingleton<PresenceViewers>();
                services.AddSingleton<IPresenceViewers>(provider => provider.GetRequiredService<PresenceViewers>());
                services.AddHostedService(provider => provider.GetRequiredService<PresenceViewers>());
                break;
            case AppRole.Gateway:
                services.AddSingleton<IPresenceConnections, NoPresence>();
                services.AddSingleton<IPresenceViewers, NoPresence>();
                break;
            case AppRole.Worker when isOn:
                services.AddSingleton<IPresenceStore, ValkeyPresenceStore>();
                services.AddSingleton<ILastSeenStore, PostgreSqlLastSeenStore>();
                services.AddHostedService<LastSeenWriter>();
                services.AddSingleton<IVisibilityCache, ValkeyVisibilityCache>();
                services.AddSingleton<Visibility>();
                services.AddHostedService<PresenceAnswers>();
                services.AddSingleton<PresenceAcl>();
                services.AddEventConsumer(
                    PresenceAcl.Name,
                    provider => provider.GetRequiredService<PresenceAcl>(),
                    events => events
                        .On<ConversationCreatedV1>(ConversationCreatedV1.EventType)
                        .On<MemberAddedV1>(MemberAddedV1.EventType)
                        .On<MemberRemovedV1>(MemberRemovedV1.EventType)
                        .On<UserProfileUpdatedV1>(UserProfileUpdatedV1.EventType));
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
