using ChatCore.Platform.Configuration;
using ChatCore.Platform.Errors;
using ChatCore.Platform.Features;
using ChatCore.Platform.Health;
using ChatCore.Platform.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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

        services.AddFeatureManagement(builder.Configuration.GetSection("Features"));
        services.AddSingleton<IFeatureFlags, ConfigurationFeatureFlags>();

        services.AddValkey();
        // The gateway gets neither the data source nor the settings, so it cannot reach the database (ADR-0004).
        if (role is not AppRole.Gateway)
        {
            services.AddPostgreSql();
        }

        services.AddRoleHealthChecks(role);
        return builder;
    }

    public static WebApplication UsePlatform(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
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
        services.AddSingleton<IConnectionMultiplexer>(provider =>
        {
            var options = ConfigurationOptions.Parse(
                provider.GetRequiredService<IOptions<RedisOptions>>().Value.Configuration);
            options.Password = provider.GetRequiredService<ISecretSource>().Find(RedisOptions.PasswordSecret);
            // Start without Valkey and connect in the background; readiness reports the state.
            options.AbortOnConnectFail = false;
            options.ConnectRetry = 1;
            // No LoggerFactory: while Valkey is down the client logs several errors per second, and readiness and the
            // callers already report it.
            return ConnectionMultiplexer.Connect(options);
        });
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
