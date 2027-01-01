using ChatCore.Media.Application;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Endpoints;
using ChatCore.Media.Infrastructure;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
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
        var role = configuration.GetAppRole();
        if (role is AppRole.Api or AppRole.Worker)
        {
            services.AddOptions<ObjectStorageOptions>().BindConfiguration(ObjectStorageOptions.Section).ValidateOnStart();
            services.AddSingleton(role is AppRole.Api ? StorageKey.Api : StorageKey.Worker);
            services.AddSingleton<IValidateOptions<ObjectStorageOptions>, ObjectStorageOptionsValidator>();
            services.AddSingleton<MediaMetrics>();
        }

        if (role is AppRole.Api)
        {
            services.AddOptions<PublicFilesOptions>().BindConfiguration(PublicFilesOptions.Section).ValidateOnStart();
            services.AddSingleton<IValidateOptions<PublicFilesOptions>, PublicFilesOptionsValidator>();
            services.AddSingleton<IObjectStorage, S3ObjectStorage>();
            services.AddSingleton<IAttachmentStore, PostgreSqlAttachmentStore>();
            services.AddSingleton<IAttachmentQuery, PostgreSqlAttachmentQuery>();
            services.AddSingleton<CreateAttachmentHandler>();
            services.AddSingleton<CompleteAttachmentHandler>();
            services.AddSingleton<ILeftoverStore, PostgreSqlLeftoverStore>();
            services.AddHostedService<LeftoverRemover>();
        }

        // Read at startup, as for the other consumers. While it is off, files wait in the event stream.
        if (role is AppRole.Worker && configuration.GetValue<bool>("Features:media.processing"))
        {
            services.AddSingleton<IProcessedFiles, S3ProcessedFiles>();
            services.AddSingleton<IProcessingStore, PostgreSqlProcessingStore>();
            services.AddSingleton<IImageProcessor, ChildProcessImageProcessor>();
            services.AddSingleton<IMalwareScanner, NoopScanner>();
            foreach (var (name, isForGifs) in ((string, bool)[])[(MediaProcessing.Name, false), (MediaProcessing.NameForGifs, true)])
            {
                services.AddEventConsumer(
                    name,
                    provider => ActivatorUtilities.CreateInstance<MediaProcessing>(provider, isForGifs),
                    events => events.On<AttachmentUploadedV1>(AttachmentUploadedV1.EventType));
            }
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
