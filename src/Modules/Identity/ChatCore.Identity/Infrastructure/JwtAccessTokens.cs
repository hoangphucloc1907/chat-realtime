using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ChatCore.Identity.Infrastructure;

/// <summary>Access tokens as JWT with ES256 (ADR-0013 §2, SEC-070).</summary>
internal sealed class JwtAccessTokens(SigningKeys keys, AccessTokenOptions options, TimeProvider time) : IAccessTokenIssuer
{
    /// <summary>SEC-070; the clocks of the servers differ a little (FM-09).</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    // RFC 9068. No other JWT that may be signed with these keys one day can pass for an access token.
    private const string TokenType = "at+jwt";
    private static readonly JsonWebTokenHandler _handler = new() { SetDefaultTimesOnTokenCreation = false };

    // Everything is set explicitly, also what is the default today.
    private readonly TokenValidationParameters _rules = new()
    {
        ValidAlgorithms = [SigningKeys.Algorithm],
        ValidTypes = [TokenType],
        RequireSignedTokens = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKeyResolver = (_, _, kid, _) => keys.Find(kid),
        TryAllIssuerSigningKeys = false,
        ValidateIssuer = true,
        ValidIssuer = options.Issuer,
        ValidateAudience = true,
        ValidAudience = options.Audience,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = ClockSkew,
    };

    public IReadOnlyList<PublicJwk> PublicKeys => keys.Public;

    public AccessToken Issue(ActiveSession session)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var text = _handler.CreateToken(new SecurityTokenDescriptor
        {
            TokenType = TokenType,
            Issuer = options.Issuer,
            Audience = options.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now + options.Lifetime,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = session.Account.UserId.ToString(),
                ["sid"] = session.SessionId.ToString(),
                ["did"] = session.DeviceId.ToString(),
                ["wid"] = session.Account.WorkspaceId.ToString(),
                ["amr"] = session.AuthenticationMethods.ToArray(),
            },
            SigningCredentials = keys.Signing,
        });
        return new AccessToken(text, options.Lifetime);
    }

    /// <summary>Null when the token is not one of ours or has expired. Whether the session still exists is not checked.</summary>
    public async Task<Caller?> ReadAsync(string token)
    {
        var result = await _handler.ValidateTokenAsync(token, _rules);
        return result.IsValid && result.SecurityToken is JsonWebToken jwt
            && Read("sub") is { } user && Read("sid") is { } session && Read("did") is { } device
            && Read("wid") is { } workspace
                ? new Caller(user, session, device, workspace)
                : null;

        Guid? Read(string claim) =>
            jwt.TryGetPayloadValue<string>(claim, out var value) && Guid.TryParse(value, out var id) ? id : null;
    }
}
