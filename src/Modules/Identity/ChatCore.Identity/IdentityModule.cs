using ChatCore.Identity.Contracts;
using ChatCore.Identity.Infrastructure;
using ChatCore.Platform.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatCore.Identity;

/// <summary>Composition point of the Identity module in the host (CG-34).</summary>
public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<DevTokenOptions>().BindConfiguration(DevTokenOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<DevTokenOptions>, DevTokenOptionsValidator>();
        switch (configuration.GetAppRole())
        {
            case AppRole.Api:
                services.AddAuthentication(DevTokenAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, DevTokenAuthenticationHandler>(
                        DevTokenAuthenticationHandler.SchemeName, configureOptions: null);
                services.AddAuthorization();
                break;
            case AppRole.Gateway:
                services.AddSingleton<IRealtimeTickets, DevRealtimeTickets>();
                break;
            case AppRole.Worker:
            default:
                break;
        }

        return services;
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints;
    }
}
