using ChatCore.Identity.Application;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Identity.Endpoints;
using ChatCore.Identity.Infrastructure;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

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
                services.AddAccounts();
                services.AddRegistration();
                services.AddAuthentication(DevTokenAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, DevTokenAuthenticationHandler>(
                        DevTokenAuthenticationHandler.SchemeName, configureOptions: null);
                services.AddAuthorization();
                break;
            case AppRole.Gateway:
                services.AddSingleton<IRealtimeTickets, DevRealtimeTickets>();
                break;
            case AppRole.Worker:
                services.AddAccounts();
                services.AddMailer();
                break;
            default:
                break;
        }

        return services;
    }

    private static void AddAccounts(this IServiceCollection services)
    {
        services.AddSingleton<IdentityMetrics>();
        services.AddDbContextFactory<IdentityDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton<IAccountStore, PostgreSqlAccountStore>();
    }

    private static void AddRegistration(this IServiceCollection services)
    {
        services.AddOptions<BreachedPasswordOptions>()
            .BindConfiguration(BreachedPasswordOptions.Section)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<BreachedPasswordOptions>, BreachedPasswordOptionsValidator>();
        services.AddHttpClient(
                PwnedPasswordsCheck.HttpClientName,
                (provider, client) => PwnedPasswordsCheck.Configure(
                    client, provider.GetRequiredService<IOptions<BreachedPasswordOptions>>().Value))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                // No span of the framework, which would contain the URL, and no traceparent to somebody else's service.
                ActivityHeadersPropagator = null,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            })
            // They write the URL, too: it contains the beginning of the password's hash (NFR-030).
            .RemoveAllLoggers();
        services.AddSingleton<IBreachedPasswordCheck, PwnedPasswordsCheck>();
        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
        services.AddSingleton<RegisterHandler>();
        services.AddSingleton<VerifyEmailHandler>();
    }

    private static void AddMailer(this IServiceCollection services)
    {
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<EmailOptions>>().Value);
        services.AddOptions<PublicOptions>()
            .BindConfiguration(PublicOptions.Section)
            .Validate(
                options => Uri.TryCreate(options.AppUrl, UriKind.Absolute, out var url)
                    && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
                    && url.Query.Length == 0 && url.Fragment.Length == 0,
                "Public__AppUrl must be the http or https URL of the web client.")
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<PublicOptions>>().Value);
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<AccountEmails>();
        services.AddSingleton<IdentityMailer>();
        services.AddEventConsumer(
            IdentityMailer.Name,
            provider => provider.GetRequiredService<IdentityMailer>(),
            events => events
                .On<UserRegisteredV1>(UserRegisteredV1.EventType)
                .On<UserVerificationRequestedV1>(UserVerificationRequestedV1.EventType)
                .On<UserRegistrationRepeatedV1>(UserRegistrationRepeatedV1.EventType));
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapAccounts();
        return endpoints;
    }
}
