using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>What a browser that receives notifications has: an address at a push service, and the keys to it.</summary>
public sealed class PushBrowser(string host = "fcm.googleapis.com") : IDisposable
{
    public ECDiffieHellman Key { get; } = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public byte[] Secret { get; } = RandomNumberGenerator.GetBytes(16);

    public string Endpoint { get; } = $"https://{host}/send/{Cluster.NewId():N}";

    public string PublicKey => VapidKeys.Encode(Key);

    public object Subscription => With();

    /// <summary>The same with one thing changed.</summary>
    public object With(string? endpoint = null, string? p256dh = null, string? auth = null) => new
    {
        endpoint = endpoint ?? Endpoint,
        keys = new { p256dh = p256dh ?? PublicKey, auth = auth ?? Base64Url.EncodeToString(Secret) },
    };

    /// <summary>
    /// As a browser does it (RFC 8291, RFC 8188), written from the standards and not with the library that encrypts: header
    /// of salt, record size and key of the sender, then one record.
    /// </summary>
    public JsonElement Read(byte[] body)
    {
        Assert.True(body.Length <= 4096, $"{body.Length} bytes");
        var salt = body.AsSpan(0, 16);
        Assert.True(BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16)) >= body.Length - 86);
        Assert.Equal(65, body[20]);
        var sender = body.AsSpan(21, 65);
        using var other = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = sender[1..33].ToArray(), Y = sender[33..].ToArray() },
        });
        var shared = HKDF.Extract(HashAlgorithmName.SHA256, Key.DeriveRawSecretAgreement(other.PublicKey), Secret);
        var material = HKDF.Expand(
            HashAlgorithmName.SHA256,
            shared,
            32,
            [.. "WebPush: info\0"u8, .. Base64Url.DecodeFromChars(PublicKey), .. sender]);
        var both = HKDF.Extract(HashAlgorithmName.SHA256, material, salt.ToArray());
        var key = HKDF.Expand(HashAlgorithmName.SHA256, both, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, both, 12, "Content-Encoding: nonce\0"u8.ToArray());
        var text = new byte[body.Length - 86 - 16];
        using var cipher = new AesGcm(key, 16);
        cipher.Decrypt(nonce, body.AsSpan(86, text.Length), body.AsSpan(body.Length - 16), text);
        var end = Array.FindLastIndex(text, value => value != 0);
        Assert.Equal(2, text[end]); // The last record.
        return JsonSerializer.Deserialize<JsonElement>(text.AsSpan(0, end));
    }

    public void Dispose() => Key.Dispose();
}
