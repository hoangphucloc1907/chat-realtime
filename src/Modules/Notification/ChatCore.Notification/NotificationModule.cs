using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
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
                services.AddPushOptions();
                services.AddSingleton<IValidateOptions<PushOptions>, VapidPublicKeyValidator>();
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
                // Read once at startup: an event that was skipped counts as processed.
                if (configuration.GetValue<bool>("Features:" + PushFeature.Flag))
                {
                    services.AddSending();
                }
                else
                {
                    services.AddEventConsumer(
                        NewMessages.Name,
                        _ => new IgnoredMessages(),
                        events => events.On<MessageCreatedV1>(MessageCreatedV1.EventType));
                }

                break;
            default:
                break;
        }

        return services;
    }

    private static void AddPushOptions(this IServiceCollection services)
    {
        services.AddOptions<PushOptions>().BindConfiguration(PushOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<PushOptions>, PushOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<PushOptions>>().Value);
        services.AddSingleton(provider => PushHosts.Parse(provider.GetRequiredService<PushOptions>().AllowedHosts)!);
    }

    private static void AddSending(this IServiceCollection services)
    {
        services.AddPushOptions();
        services.AddSingleton<IValidateOptions<PushOptions>, PushSenderValidator>();
        services.AddSingleton(provider => new PushRules(
            PushRules.ActiveFor, TimeSpan.FromSeconds(provider.GetRequiredService<PushOptions>().CoalesceSeconds)));
        services.AddSingleton(provider => new VapidSignatures(
            PushSenderValidator.FindKeys(provider.GetRequiredService<ISecretSource>())!,
            provider.GetRequiredService<PushOptions>().VapidSubject,
            provider.GetRequiredService<TimeProvider>()));
        services.AddTransient<WithoutBody>();
        services.AddHttpClient(WebPushProvider.HttpClientName, client => client.Timeout = WebPushProvider.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // Anywhere else than to a host of the list (TH-17).
                AllowAutoRedirect = false,
                UseCookies = false,
                EnableMultipleHttp2Connections = true,
                // No span of the framework, which would contain the address, and no traceparent to somebody else's service.
                ActivityHeadersPropagator = null,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            .AddHttpMessageHandler<WithoutBody>()
            // They write the address, too: whoever knows it can recognise the browser by it.
            .RemoveAllLoggers();
        services.AddSingleton<PushServiceMetrics>();
        services.AddSingleton<IPushProvider, WebPushProvider>();
        services.AddSingleton<NotificationMetrics>();
        services.AddSingleton<IPendingPushes, PostgreSqlPendingPushes>();
        services.AddSingleton<NewMessages>();
        services.AddEventConsumer(
            NewMessages.Name,
            provider => provider.GetRequiredService<NewMessages>(),
            events => events.On<MessageCreatedV1>(MessageCreatedV1.EventType));
        services.AddHostedService<PushDispatcher>();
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
