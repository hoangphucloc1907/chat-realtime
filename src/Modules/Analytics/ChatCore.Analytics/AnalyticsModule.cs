using ChatCore.Analytics.Application;
using ChatCore.Analytics.Application.Ports;
using ChatCore.Analytics.Infrastructure;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.Analytics;

/// <summary>Composition point of the Analytics module in the host (CG-34).</summary>
public static class AnalyticsModule
{
    /// <summary>
    /// Read once at startup and not through IFeatureFlags for each event: an event skipped by the handler would count as
    /// processed. Without the consumer, the events wait on the stream.
    /// </summary>
    private const string ConsumerFlag = "Features:analytics.consumer";

    public static IServiceCollection AddAnalyticsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetAppRole() is AppRole.Worker && configuration.GetValue<bool>(ConsumerFlag))
        {
            services.AddSingleton<ISenderActivityStore, PostgreSqlSenderActivityStore>();
            services.AddSingleton<AnalyticsConsumer>();
            services.AddEventConsumer(
                AnalyticsConsumer.Name,
                provider => provider.GetRequiredService<AnalyticsConsumer>(),
                events => events.On<MessageCreatedV1>(MessageCreatedV1.EventType));
        }

        return services;
    }
}
