using ChatCore.Media.Application;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Endpoints;
using ChatCore.Media.Infrastructure;
using ChatCore.Platform.Configuration;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatCore.Media;

/// <summary>Composition point of the Media module in the host (CG-34).</summary>
public static class MediaModule
{
    public static IServiceCollection AddMediaModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetAppRole() is AppRole.Api)
        {
            services.AddOptions<ObjectStorageOptions>().BindConfiguration(ObjectStorageOptions.Section).ValidateOnStart();
            services.AddSingleton<IValidateOptions<ObjectStorageOptions>, ObjectStorageOptionsValidator>();
            services.AddOptions<PublicFilesOptions>().BindConfiguration(PublicFilesOptions.Section).ValidateOnStart();
            services.AddSingleton<IValidateOptions<PublicFilesOptions>, PublicFilesOptionsValidator>();
            services.AddSingleton<IObjectStorage, S3ObjectStorage>();
            services.AddSingleton<IAttachmentStore, PostgreSqlAttachmentStore>();
            services.AddSingleton<MediaMetrics>();
            services.AddSingleton<CreateAttachmentHandler>();
            services.AddSingleton<CompleteAttachmentHandler>();
        }

        return services;
    }

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapAttachments();
        return endpoints;
    }
}
