using ChatCore.Messaging.Application;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Endpoints;
using ChatCore.Messaging.Infrastructure;
using ChatCore.Platform.Configuration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.Messaging;

/// <summary>Composition point of the Messaging module in the host (CG-34).</summary>
public static class MessagingModule
{
    public static IServiceCollection AddMessagingModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetAppRole() is AppRole.Api)
        {
            services.AddSingleton<MessagingMetrics>();
            services.AddSingleton<SendMessageHandler>();
            services.AddSingleton<IMessageStore, PostgreSqlMessageStore>();
            services.AddSingleton<FanoutQueue>();
            services.AddSingleton<IRealtimeFanout, ValkeyRealtimeFanout>();
            services.AddHostedService<FanoutDispatcher>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapMessagingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapMessages();
        return endpoints;
    }
}
