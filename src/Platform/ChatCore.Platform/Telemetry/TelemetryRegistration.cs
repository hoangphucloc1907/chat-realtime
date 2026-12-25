using System.Reflection;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Health;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace ChatCore.Platform.Telemetry;

internal static class TelemetryRegistration
{
    /// <summary>Prefix of every ActivitySource and Meter in this repo.</summary>
    private const string OwnSources = "ChatCore.*";

    public static void AddTelemetry(this WebApplicationBuilder builder, AppRole role)
    {
        var service = new ServiceIdentity(role.ToConfigurationValue(), ReadVersion());

        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(options => options.FormatterName = JsonLogFormatter.FormatterName);
        builder.Services.AddSingleton(service);
        builder.Logging.AddConsoleFormatter<JsonLogFormatter, ConsoleFormatterOptions>(
            options => options.IncludeScopes = true);

        // An invalid value is reported by OtelOptionsValidator when the host starts; nothing is exported until then.
        var options = OtelOptions.Read(builder.Configuration);
        if (new OtelOptionsValidator().Validate(null, options).Failed)
        {
            return;
        }

        // The ratio also decides for a traceparent from outside, or any caller could switch sampling on or off. All roles
        // reach the same decision, because it depends only on the trace ID.
        var ratio = new TraceIdRatioBasedSampler(options.TraceSampleRatio);
        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(service.Name, "chat-core", service.Version))
            .WithTracing(tracing => tracing
                .SetSampler(new ParentBasedSampler(ratio, remoteParentSampled: ratio, remoteParentNotSampled: ratio))
                .AddSource(OwnSources, "Npgsql")
                .AddAspNetCoreInstrumentation(instrumentation =>
                {
                    instrumentation.Filter = context => !context.Request.Path.StartsWithSegments(HealthEndpoints.Prefix);
                    // The query of the WebSocket has the ticket. The library masks values too, unless an environment
                    // variable tells it not to.
                    instrumentation.EnrichWithHttpRequest = (activity, _) => activity.SetTag("url.query", null);
                }))
            .WithMetrics(metrics => metrics
                .AddMeter(
                    OwnSources, "Npgsql", "System.Runtime",
                    "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel"));
        if (options.Endpoint.Length > 0)
        {
            telemetry
                .WithLogging(
                    logging => logging.AddProcessor(new LogFieldFilter()),
                    logging => logging.IncludeFormattedMessage = true)
                .UseOtlpExporter(
                    OpenTelemetry.Exporter.OtlpExportProtocol.Grpc, new Uri(options.Endpoint));
        }
    }

    // SourceLink appends "+<commit>" to the version.
    private static string ReadVersion() =>
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "unknown";

    public static string ToConfigurationValue(this AppRole role) => role switch
    {
        AppRole.Api => "api",
        AppRole.Gateway => "gateway",
        AppRole.Worker => "worker",
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };
}

internal sealed record ServiceIdentity(string Name, string Version);
