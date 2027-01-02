using ChatCore.Identity.Contracts;
using ChatCore.Notification.Application;
using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using ChatCore.Notification.Endpoints;
using ChatCore.Notification.Infrastructure;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatCore.Notification;

/// <summary>Composition point of the Notification module in the host (CG-34).</summary>
public static class NotificationModule
{
    public static IServiceCollection AddNotificationModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        switch (configuration.GetAppRole())
        {
            case AppRole.Api:
                services.AddStore();
                services.AddOptions<PushOptions>().BindConfiguration(PushOptions.Section).ValidateOnStart();
                services.AddSingleton<IValidateOptions<PushOptions>, PushOptionsValidator>();
                services.AddSingleton<IValidateOptions<PushOptions>, VapidPublicKeyValidator>();
                services.AddSingleton(provider =>
                    PushHosts.Parse(provider.GetRequiredService<IOptions<PushOptions>>().Value.AllowedHosts)!);
                services.AddSingleton(provider =>
                    VapidPublicKeyValidator.FindPublicKey(provider.GetRequiredService<ISecretSource>())!);
                services.AddSingleton<NotificationMetrics>();
                services.AddSingleton<ReadPublicKeyHandler>();
                services.AddSingleton<SubscribeHandler>();
                services.AddSingleton<UnsubscribeHandler>();
                break;
            case AppRole.Worker:
                services.AddStore();
                // Whatever the flag says: what was stored while it was on has to go when its session ends.
                services.AddSingleton<EndedSubscriptions>();
                services.AddEventConsumer(
                    EndedSubscriptions.Name,
                    provider => provider.GetRequiredService<EndedSubscriptions>(),
                    events => events.On<SessionRevokedV1>(SessionRevokedV1.EventType));
                break;
            default:
                break;
        }

        return services;
    }

    private static void AddStore(this IServiceCollection services) =>
        services.AddSingleton<IPushSubscriptionStore, PostgreSqlPushSubscriptionStore>();

    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPush();
        return endpoints;
    }
}
