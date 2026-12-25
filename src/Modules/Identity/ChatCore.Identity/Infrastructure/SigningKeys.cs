using System.Security.Cryptography;
using System.Text.Json;
using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// The keys of the access tokens (ADR-0013 §8): one signs, all of them verify. So the signing key can change while tokens
/// of the old one are still in use (runbook RB-11).
/// </summary>
internal sealed class SigningKeys
{
    public const string Secret = "jwt_signing_keys";
    public const string Algorithm = SecurityAlgorithms.EcdsaSha256;
    private const string Curve = "P-256";
    private const string SignOperation = "sign";
    private readonly Dictionary<string, SecurityKey> _verifying = new(StringComparer.Ordinal);

    private SigningKeys(IEnumerable<JsonWebKey> keys)
    {
        var published = new List<PublicJwk>();
        foreach (var key in keys)
        {
            if (key.Kty != "EC" || key.Crv != Curve || string.IsNullOrEmpty(key.Kid))
            {
                throw new FormatException($"every key needs a kid, the type EC and the curve {Curve}");
            }

            var point = new ECPoint { X = Decode(key.X), Y = Decode(key.Y) };
            if (!_verifying.TryAdd(key.Kid, Import(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = point }, key.Kid)))
            {
                throw new FormatException("two keys have the same kid");
            }

            published.Add(new PublicJwk("EC", Curve, key.Kid, "sig", Algorithm, key.X, key.Y));
            if (!key.KeyOps.Contains(SignOperation))
            {
                continue;
            }

            if (Signing is not null)
            {
                throw new FormatException("two keys have the operation sign");
            }

            // Importing also checks that private and public part belong together.
            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = point,
                D = Decode(key.D),
            };
            Signing = new SigningCredentials(Import(parameters, key.Kid), Algorithm);
        }

        if (Signing is null)
        {
            throw new FormatException("no key has the operation sign");
        }

        Public = published;
    }

    public SigningCredentials Signing { get; } = null!;

    /// <summary>For the JWK Set endpoint: without the private parts.</summary>
    public IReadOnlyList<PublicJwk> Public { get; }

    /// <summary>Only the key that the token names, and none for a token without a kid.</summary>
    public IEnumerable<SecurityKey> Find(string? kid) =>
        kid is not null && _verifying.TryGetValue(kid, out var key) ? [key] : [];

    /// <exception cref="FormatException">The message says what is wrong, but not what the secret contains.</exception>
    public static SigningKeys Read(ISecretSource secrets)
    {
        var text = secrets.Find(Secret) ?? throw new FormatException("it is missing or not readable");
        try
        {
            return new SigningKeys(JsonWebKeySet.Create(text).Keys);
        }
        // What the libraries throw may quote the key.
        catch (Exception exception) when (exception is ArgumentException or JsonException or CryptographicException)
        {
            throw new FormatException("it is not a JWK Set with private keys");
        }
    }

    /// <summary>The exception of the library may quote the text.</summary>
    private static byte[] Decode(string? text)
    {
        try
        {
            return Base64UrlEncoder.DecodeBytes(text);
        }
        catch (FormatException)
        {
            throw new FormatException("a key is not encoded as base64url");
        }
    }

    private static ECDsaSecurityKey Import(ECParameters parameters, string kid) =>
        new(ECDsa.Create(parameters)) { KeyId = kid };
}

/// <summary>Stops the process at startup when the keys cannot be used (CG-07).</summary>
internal sealed class SigningKeysValidator(ISecretSource secrets) : IValidateOptions<AccessTokenOptions>
{
    public ValidateOptionsResult Validate(string? name, AccessTokenOptions options)
    {
        try
        {
            SigningKeys.Read(secrets);
            return ValidateOptionsResult.Success;
        }
        catch (FormatException exception)
        {
            return ValidateOptionsResult.Fail($"The secret {SigningKeys.Secret} cannot be used: {exception.Message}.");
        }
    }
}
