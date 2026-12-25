using System.Text.Json;
using ChatCore.Identity.Application.Ports;

namespace ChatCore.Identity.Application;

/// <summary>
/// What the client needs to go on (ADR-0013). The refresh token belongs only into the cookie; without one the cookie stays.
/// </summary>
internal sealed record SignedIn(string? RefreshToken, TimeSpan RefreshTokenLifetime, TokenView Body)
{
    public static SignedIn From(ActiveSession session, IAccessTokenIssuer accessTokens)
    {
        var (text, lifetime) = accessTokens.Issue(session);
        return new SignedIn(
            session.Token?.Reveal(),
            session.TokenLifetime,
            new TokenView(
                text,
                "Bearer",
                (int)lifetime.TotalSeconds,
                session.SessionId,
                session.DeviceId,
                AccountView.From(session.Account)));
    }
}

/// <summary>The schema TokenResponse of openapi.yaml.</summary>
internal sealed record TokenView(
    string AccessToken, string TokenType, int ExpiresIn, Guid SessionId, Guid DeviceId, AccountView User);

/// <summary>The schema Me of openapi.yaml: the account as its owner sees it.</summary>
internal sealed record AccountView(
    Guid Id,
    string Status,
    string? Email,
    bool EmailVerified,
    string? Username,
    string DisplayName,
    Guid? AvatarAttachmentId,
    string Locale,
    bool PresenceHidden,
    bool PushPreviewEnabled,
    string PlatformRole,
    bool MfaEnabled)
{
    public static AccountView From(OwnAccount account) => new(
        account.UserId,
        JsonNamingPolicy.SnakeCaseLower.ConvertName(account.Status.ToString()),
        account.Email,
        account.IsEmailVerified,
        account.Username,
        account.DisplayName,
        account.AvatarAttachmentId,
        account.Locale,
        account.IsPresenceHidden,
        account.IsPushPreviewEnabled,
        account.IsAdministrator ? "admin" : "none",
        account.IsMfaEnabled);
}

/// <summary>A JWK Set (RFC 7517), with which other servers verify access tokens (ADR-0013 §8).</summary>
internal sealed record PublicKeySet(IReadOnlyList<PublicJwk> Keys);

internal sealed class PublicKeysHandler(IAccessTokenIssuer accessTokens)
{
    public PublicKeySet Handle() => new(accessTokens.PublicKeys);
}
