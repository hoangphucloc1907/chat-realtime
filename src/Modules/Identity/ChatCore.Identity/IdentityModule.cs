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
                services.AddSessions();
                services.AddPasswords();
                services.AddProfile();
                services.AddRealtimeTickets();
                services.AddDirectory();
                services.AddAuthentication(BearerAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, BearerAuthenticationHandler>(
                        BearerAuthenticationHandler.SchemeName, configureOptions: null);
                services.AddAuthorization();
                break;
            case AppRole.Gateway:
                services.AddSingleton<IRealtimeTickets, ValkeyRealtimeTickets>();
                services.AddSingleton<IEndedSessions, ValkeyEndedSessions>();
                break;
            case AppRole.Worker:
                services.AddAccounts();
                services.AddMailer();
                services.AddSingleton<IEndedSessions, ValkeyEndedSessions>();
                services.AddSingleton<IHiddenPeople, PostgreSqlHiddenPeople>();
                services.AddSingleton<IUserDirectory, PostgreSqlUserDirectory>();
                services.AddSingleton<INotificationProfiles, PostgreSqlNotificationProfiles>();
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
        services.AddOptions<PasswordWorkOptions>()
            .BindConfiguration(PasswordWorkOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<PasswordWorkOptions>>().Value);
        services.AddSingleton<PasswordWork>();
        services.AddSingleton<NewPasswords>();
        services.AddSingleton<RegisterHandler>();
        services.AddSingleton<VerifyEmailHandler>();
        services.AddSingleton<CheckVerificationLinkHandler>();
    }

    private static void AddSessions(this IServiceCollection services)
    {
        services.AddOptions<AccessTokenOptions>()
            .BindConfiguration(AccessTokenOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AccessTokenOptions>, SigningKeysValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<AccessTokenOptions>>().Value);
        services.AddPublicOptions();
        services.AddSingleton(provider => SigningKeys.Read(provider.GetRequiredService<ISecretSource>()));
        services.AddSingleton<JwtAccessTokens>();
        services.AddSingleton<IAccessTokenIssuer>(provider => provider.GetRequiredService<JwtAccessTokens>());
        services.AddSingleton<PostgreSqlSessionStore>();
        services.AddSingleton<ISessionStore>(provider => provider.GetRequiredService<PostgreSqlSessionStore>());
        services.AddSingleton<IRevokedSessions, ValkeyRevokedSessions>();
        services.AddSingleton<SignInHandler>();
        services.AddSingleton<RefreshHandler>();
        services.AddSingleton<SignOutHandler>();
        services.AddSingleton<PublicKeysHandler>();
        services.AddSingleton<ISessionList>(provider => provider.GetRequiredService<PostgreSqlSessionStore>());
        services.AddSingleton<SessionListAccess>();
        services.AddSingleton<ListSessionsHandler>();
        services.AddSingleton<RemoteSignOutHandler>();
    }

    private static void AddPasswords(this IServiceCollection services)
    {
        services.AddSingleton<IPasswordStore>(provider => provider.GetRequiredService<PostgreSqlSessionStore>());
        services.AddSingleton<ForgotPasswordHandler>();
        services.AddSingleton<ResetPasswordHandler>();
        services.AddSingleton<CheckPasswordResetLinkHandler>();
        services.AddSingleton<ChangePasswordHandler>();
    }

    private static void AddProfile(this IServiceCollection services)
    {
        services.AddSingleton<IProfileStore, PostgreSqlProfileStore>();
        services.AddSingleton<ReadProfileHandler>();
        services.AddSingleton<UpdateProfileHandler>();
        services.AddSingleton<ChangeUsernameHandler>();
    }

    private static void AddRealtimeTickets(this IServiceCollection services)
    {
        services.AddOptions<RealtimeOptions>()
            .BindConfiguration(RealtimeOptions.Section)
            .Validate(options => options.IsValid, "Public__RealtimeUrl must be the ws or wss URL of the gateways.")
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<RealtimeOptions>>().Value);
        services.AddSingleton<ISessionExpiry, PostgreSqlSessionExpiry>();
        services.AddSingleton<IRealtimeTicketStore, ValkeyRealtimeTickets>();
        services.AddSingleton<IssueRealtimeTicketHandler>();
    }

    private static void AddDirectory(this IServiceCollection services)
    {
        services.AddSingleton<PostgreSqlUserDirectory>();
        services.AddSingleton<IUserDirectory>(provider => provider.GetRequiredService<PostgreSqlUserDirectory>());
        services.AddSingleton<IUsernameLookup>(provider => provider.GetRequiredService<PostgreSqlUserDirectory>());
        services.AddSingleton<LookupUserHandler>();
    }

    private static void AddPublicOptions(this IServiceCollection services)
    {
        services.AddOptions<PublicOptions>()
            .BindConfiguration(PublicOptions.Section)
            .Validate(
                options => Uri.TryCreate(options.AppUrl, UriKind.Absolute, out var url)
                    && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
                    && url.Query.Length == 0 && url.Fragment.Length == 0,
                "Public__AppUrl must be the http or https URL of the web client.")
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<PublicOptions>>().Value);
    }

    private static void AddMailer(this IServiceCollection services)
    {
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.Section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<EmailOptions>>().Value);
        services.AddPublicOptions();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<AccountEmails>();
        services.AddSingleton<IdentityMailer>();
        services.AddEventConsumer(
            IdentityMailer.Name,
            provider => provider.GetRequiredService<IdentityMailer>(),
            events => events
                .On<UserRegisteredV1>(UserRegisteredV1.EventType)
                .On<UserVerificationRequestedV1>(UserVerificationRequestedV1.EventType)
                .On<UserRegistrationRepeatedV1>(UserRegistrationRepeatedV1.EventType)
                .On<UserPasswordResetRequestedV1>(UserPasswordResetRequestedV1.EventType)
                .On<UserPasswordChangedV1>(UserPasswordChangedV1.EventType));
    }

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapAccounts();
        endpoints.MapSessions();
        endpoints.MapSessionList();
        endpoints.MapPasswords();
        endpoints.MapProfile();
        endpoints.MapRealtimeTickets();
        endpoints.MapUsers();
        return endpoints;
    }
}
