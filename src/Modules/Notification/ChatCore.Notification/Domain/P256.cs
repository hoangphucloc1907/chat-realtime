using System.Buffers.Text;
using System.Security.Cryptography;

namespace ChatCore.Notification.Domain;

/// <summary>Checks of keys for Web Push (RFC 8291, RFC 8292). The cryptography itself is in the library that sends.</summary>
internal static class P256
{
    private const int CoordinateLength = 32;
    private const byte Uncompressed = 0x04;

    /// <summary>An uncompressed point on the curve P-256 in base64url, as browsers give it.</summary>
    public static bool IsPublicKey(string text)
    {
        if (Decode(text) is not { Length: 1 + (2 * CoordinateLength) } bytes || bytes[0] != Uncompressed)
        {
            return false;
        }

        try
        {
            // Throws when the point is not on the curve.
            using var key = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = bytes[1..(1 + CoordinateLength)], Y = bytes[(1 + CoordinateLength)..] },
            });
            return true;
        }
        // Which one depends on the library of the operating system.
        catch (Exception exception) when (exception is CryptographicException or ArgumentException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The secret with which a browser proves to itself that a message comes from us: 16 bytes.</summary>
    public static bool IsAuthSecret(string text) => Decode(text) is { Length: 16 };

    /// <summary>Whether browsers that know the public key accept what the private one signs.</summary>
    public static bool IsPair(string publicKey, string privateKey)
    {
        if (!IsPublicKey(publicKey) || Decode(privateKey) is not { Length: CoordinateLength } secret)
        {
            return false;
        }

        try
        {
            var point = Decode(publicKey)!;
            using var signer = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, D = secret });
            using var verifier = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = point[1..(1 + CoordinateLength)], Y = point[(1 + CoordinateLength)..] },
            });
            var signature = signer.SignData(point, HashAlgorithmName.SHA256);
            return verifier.VerifyData(point, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static byte[]? Decode(string text)
    {
        try
        {
            return Base64Url.DecodeFromChars(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
