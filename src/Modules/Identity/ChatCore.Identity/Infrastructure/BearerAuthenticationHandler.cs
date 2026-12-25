using System.Text.Encodings.Web;
using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// The Bearer scheme of the api role: an access token of a session that has not ended (ADR-0013 §5). A development token
/// is looked at only where they are switched on, which is possible only in Development, and never passes for a JWT or the
/// other way round: a JWT begins with an encoded brace.
/// </summary>
internal sealed class BearerAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<DevTokenOptions> devTokens,
    JwtAccessTokens accessTokens,
    IRevokedSessions revoked) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Bearer";
    private const string Prefix = SchemeName + " ";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var token = header[Prefix.Length..];
        if (devTokens.Value.DevTokens && DevToken.TryParse(token, out var developer))
        {
            return Accept(developer);
        }

        // The reasons are for the log of the framework, so they do not contain the token.
        if (await accessTokens.ReadAsync(token) is not { } caller)
        {
            return AuthenticateResult.Fail("Invalid token");
        }

        return await revoked.ContainsAsync(caller.SessionId, Context.RequestAborted)
            ? AuthenticateResult.Fail("The session has ended")
            : Accept(caller);
    }

    private static AuthenticateResult Accept(Caller caller) =>
        AuthenticateResult.Success(new AuthenticationTicket(caller.ToPrincipal(SchemeName), SchemeName));
}
