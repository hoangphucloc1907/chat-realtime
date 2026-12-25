using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using ChatCore.Identity.Contracts;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Development sign-in until accounts exist (STORY-0102 and STORY-0106 replace it). The token
/// <c>dev.{user_id}.{device_id}</c> is accepted as it is, without any proof, so the process refuses to start with it
/// outside the Development environment.
/// </summary>
internal sealed class DevTokenOptions
{
    public const string Section = "Auth";

    public bool DevTokens { get; set; }
}

internal sealed class DevTokenOptionsValidator(IHostEnvironment environment) : IValidateOptions<DevTokenOptions>
{
    public ValidateOptionsResult Validate(string? name, DevTokenOptions options) =>
        options.DevTokens && !environment.IsDevelopment()
            ? ValidateOptionsResult.Fail("Auth__DevTokens lets anyone act as any user; it is allowed only in Development.")
            : ValidateOptionsResult.Success;
}

internal static class DevToken
{
    /// <summary>The only workspace until workspaces can be created.</summary>
    public static readonly Guid WorkspaceId = Guid.Parse("00000000-0000-7000-8000-000000000001");

    public static bool TryParse(string token, [NotNullWhen(true)] out Caller? caller)
    {
        var parts = token.Split('.');
        if (parts is ["dev", var user, var device]
            && Guid.TryParse(user, out var userId)
            && Guid.TryParse(device, out var deviceId))
        {
            // One session per device is enough for development.
            caller = new Caller(userId, SessionId: deviceId, deviceId, WorkspaceId);
            return true;
        }

        caller = null;
        return false;
    }
}

/// <summary>The Bearer scheme of the api role. Without dev tokens nobody can sign in yet, so every request gets 401.</summary>
internal sealed class DevTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<DevTokenOptions> devTokens) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Bearer";
    private const string Prefix = SchemeName + " ";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!devTokens.Value.DevTokens || !header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        return Task.FromResult(DevToken.TryParse(header[Prefix.Length..], out var caller)
            ? AuthenticateResult.Success(new AuthenticationTicket(caller.ToPrincipal(SchemeName), SchemeName))
            : AuthenticateResult.Fail("Invalid token"));
    }
}

/// <summary>Accepts the development token as the ticket, for the gateway role.</summary>
internal sealed class DevRealtimeTickets(IOptions<DevTokenOptions> options) : IRealtimeTickets
{
    public ValueTask<ConnectionIdentity?> ConsumeAsync(string ticket, CancellationToken cancellationToken) =>
        ValueTask.FromResult(options.Value.DevTokens && DevToken.TryParse(ticket, out var caller)
            ? new ConnectionIdentity(caller.UserId, caller.SessionId, caller.DeviceId, caller.WorkspaceId)
            : null);
}
