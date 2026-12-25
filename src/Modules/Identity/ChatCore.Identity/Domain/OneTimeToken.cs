using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace ChatCore.Identity.Domain;

/// <summary>
/// The secret in the link of an e-mail (SEC-041). Only its hash is stored, so whoever reads the database cannot use it. A
/// plain SHA-256 is enough, because 256 random bits cannot be guessed.
/// </summary>
internal static class OneTimeToken
{
    private const int Bytes = 32;

    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
