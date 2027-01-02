using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>One key of the secret jwt_signing_keys, made for a test run.</summary>
public sealed class TestKey(string kid)
{
    private static readonly string[] _signAndVerify = ["sign", "verify"];
    private static readonly string[] _verify = ["verify"];

    public ECDsa Key { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public string Kid { get; } = kid;

    public object ToJwk(bool signs, bool isPrivate = true)
    {
        var parameters = Key.ExportParameters(includePrivateParameters: true);
        return new Dictionary<string, object?>
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["kid"] = Kid,
            ["alg"] = "ES256",
            ["key_ops"] = signs ? _signAndVerify : _verify,
            ["x"] = Base64Url.EncodeToString(parameters.Q.X),
            ["y"] = Base64Url.EncodeToString(parameters.Q.Y),
            ["d"] = isPrivate ? Base64Url.EncodeToString(parameters.D) : null,
        }.Where(entry => entry.Value is not null).ToDictionary();
    }

    /// <summary>The content of the secret; the first key signs.</summary>
    public static string SetOf(params TestKey[] keys) => JsonSerializer.Serialize(
        new { keys = keys.Select((key, index) => key.ToJwk(signs: index == 0)) });
}

/// <summary>The keys with which the server of a test signs its pushes.</summary>
public sealed class VapidKeys
{
    public static VapidKeys Current { get; } = new();

    private VapidKeys()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Public = Encode(key);
        Private = Base64Url.EncodeToString(key.ExportParameters(includePrivateParameters: true).D);
    }

    public string Public { get; }

    public string Private { get; }

    /// <summary>The point without compression, in base64url.</summary>
    public static string Encode(ECDiffieHellman key)
    {
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        return Base64Url.EncodeToString([0x04, .. point.X!, .. point.Y!]);
    }
}
