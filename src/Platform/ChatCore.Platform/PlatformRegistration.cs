using ChatCore.Platform.Audit;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Data;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Events;
using ChatCore.Platform.Features;
using ChatCore.Platform.Health;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Json;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.Paging;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Realtime;
using ChatCore.Platform.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.FeatureManagement;
using Npgsql;
using StackExchange.Redis;

namespace ChatCore.Platform;

/// <summary>What every role needs before any module is added.</summary>
public static class PlatformRegistration
{
    /// <summary>SEC-002. Files do not pass through the API (ADR-0012).</summary>
    private const long MaxRequestBodyBytes = 64 * 1024;

    public static WebApplicationBuilder AddPlatform(this WebApplicationBuilder builder, AppRole role)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ISecretSource>(new FileSecretSource(
            builder.Configuration[FileSecretSource.PathKey] ?? FileSecretSource.DefaultPath));

        builder.AddTelemetry(role);
        services.AddOptions<OtelOptions>().BindConfiguration(OtelOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<OtelOptions>, OtelOptionsValidator>();

        // Registered before AddProblemDetails, because the first writer that accepts the problem wins.
        services.AddSingleton<IProblemDetailsWriter, ProblemWriter>();
        services.AddProblemDetails();

        services.ConfigureHttpJsonOptions(options => WireJson.Configure(options.SerializerOptions));
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = MaxRequestBodyBytes);

        services.AddFeatureManagement(builder.Configuration.GetSection("Features"));
        services.AddSingleton<IFeatureFlags, ConfigurationFeatureFlags>();

        services.AddValkey();
        services.AddSingleton<IReceiptCommands, ValkeyReceiptCommands>();
        // The gateway gets neither the data source nor the settings, so it cannot reach the database (ADR-0004).
        if (role is not AppRole.Gateway)
        {
            services.AddPostgreSql();
            services.AddSingleton<DataEpochSource>();
            services.AddHostedService<DataEpochPublisher>();
            services.AddSingleton<IAuditLog, PostgreSqlAuditLog>();
            services.AddSingleton<OutboxSignal>();
            services.AddHostedService(provider => provider.GetRequiredService<OutboxSignal>());
            services.AddSingleton<IOutboxWriter, PostgreSqlOutboxWriter>();
            services.AddRateLimiting();
        }

        if (role is AppRole.Worker)
        {
            services.AddEvents();
        }

        if (role is AppRole.Api)
        {
            services.AddSingleton<IIdempotencyKeys, PostgreSqlIdempotencyKeys>();
            services.AddOptions<CursorOptions>().ValidateOnStart();
            services.AddSingleton<IValidateOptions<CursorOptions>, CursorOptionsValidator>();
            services.AddSingleton<CursorProtector>();
        }

        services.AddRoleHealthChecks(role);
        return builder;
    }

    public static WebApplication UsePlatform(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        // Before the host creates the background services: they need the options too, and the first invalid one would
        // hide the others.
        app.Services.GetRequiredService<IStartupValidator>().Validate();
        app.UseClientAddress();
        app.UseSecurityHeaders();
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
                ? badRequest.StatusCode
                : StatusCodes.Status500InternalServerError,
            // A request the client got wrong is not an error of ours (CG-27).
            SuppressDiagnosticsCallback = context => context.Exception is BadHttpRequestException,
        });
        app.UseStatusCodePages();
        app.MapHealthEndpoints();
        return app;
    }

    /// <summary>
    /// Replaces the address of our reverse proxy with the one it reports. X-Forwarded-For is read from the end, where the
    /// nearest proxy adds its entry, as long as the entries are proxies of ours (two in the public demo). The first other
    /// address is the client; everything before it was sent by the client and proves nothing.
    /// </summary>
    private static void UseClientAddress(this WebApplication app)
    {
        var networks = ProxyOptions.ReadTrustedNetworks(app.Configuration);
        if (networks.Count == 0)
        {
            return;
        }

        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = null };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var network in networks)
        {
            options.KnownIPNetworks.Add(network);
        }

        app.UseForwardedHeaders(options);
    }

    /// <summary>api-guidelines §10. Strict-Transport-Security is set where TLS ends.</summary>
    private static void UseSecurityHeaders(this WebApplication app) =>
        app.Use((context, next) =>
        {
            // At the last moment, because the exception handler clears the headers before it writes its answer.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.CacheControl = "no-store";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            });
            return next(context);
        });

    /// <summary>The relay and what event consumers need; the consumers themselves are registered by the modules.</summary>
    private static void AddEvents(this IServiceCollection services)
    {
        services.AddValidatedOptions<OutboxOptions>(OutboxOptions.Section);
        services.AddSingleton<OutboxMetrics>();
        services.AddSingleton<IEventBus, ValkeyEventBus>();
        services.AddHostedService<OutboxRelay>();
        services.AddSingleton<OutboxReplay>();

        services.AddValidatedOptions<EventsOptions>(EventsOptions.Section);
        services.AddSingleton<ConsumerMetrics>();
        services.AddSingleton<ProcessedEvents>();
        services.AddSingleton<EventStreamTrimmer>();
    }

    private static void AddRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<RateLimitOptions>().BindConfiguration(RateLimitOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RateLimitOptions>, RateLimitOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<RateLimitOptions>>().Value);
        services.AddSingleton<ValkeyRateLimiter>();
        services.AddSingleton<LocalRateLimiter>();
        services.AddSingleton<RateLimitMetrics>();
        services.AddSingleton<IRateLimiter, RateLimiter>();
    }

    private static void AddValidatedOptions<T>(this IServiceCollection services, string section)
        where T : class
    {
        services.AddOptions<T>().BindConfiguration(section).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<T>>().Value);
    }

    private static void AddPostgreSql(this IServiceCollection services)
    {
        services.AddOptions<DatabaseOptions>().BindConfiguration(DatabaseOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<DatabaseOptions>, DatabaseOptionsValidator>();
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<DatabaseOptions>>().Value;
            var builder = new NpgsqlDataSourceBuilder(options.ConnectionString);
            builder.ConnectionStringBuilder.Password =
                provider.GetRequiredService<ISecretSource>().Find(DatabaseOptions.PasswordSecret);
            return builder.UseLoggerFactory(provider.GetRequiredService<ILoggerFactory>()).Build();
        });
    }

    private static void AddValkey(this IServiceCollection services)
    {
        services.AddOptions<RedisOptions>().BindConfiguration(RedisOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<RedisOptions>, RedisOptionsValidator>();
        services.AddSingleton<ValkeyConnections>();
        services.AddSingleton(provider => provider.GetRequiredService<ValkeyConnections>().Connect());
        services.AddHostedService<ValkeyConnector>();
    }

    /// <summary>
    /// Connects before the first request, which would otherwise wait for the connection timeout when Valkey hangs.
    /// </summary>
    private sealed class ValkeyConnector(IServiceProvider services) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            services.GetRequiredService<IConnectionMultiplexer>();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
