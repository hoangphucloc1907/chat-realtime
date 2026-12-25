namespace ChatCore.Identity.Application.Ports;

internal sealed record AccessToken(string Text, TimeSpan Lifetime);

/// <summary>A public key as it appears in a JWK Set (RFC 7517).</summary>
internal sealed record PublicJwk(string Kty, string Crv, string Kid, string Use, string Alg, string X, string Y);

/// <summary>Signs access tokens (ADR-0013 §2).</summary>
internal interface IAccessTokenIssuer
{
    /// <summary>With which others can verify the tokens (ADR-0013 §8).</summary>
    IReadOnlyList<PublicJwk> PublicKeys { get; }

    AccessToken Issue(ActiveSession session);
}
