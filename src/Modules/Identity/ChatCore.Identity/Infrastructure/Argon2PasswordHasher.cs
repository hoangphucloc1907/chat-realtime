using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ChatCore.Identity.Application.Ports;
using NSec.Cryptography;

namespace ChatCore.Identity.Infrastructure;

/// <summary>
/// Argon2id of libsodium. The parameters are the minimum of the OWASP Password Storage Cheat Sheet (ADR-0013 §1); raise
/// them here, and hashes made with the old ones still verify.
/// </summary>
internal sealed partial class Argon2PasswordHasher : IPasswordHasher
{
    private const int MemoryKibibytes = 19_456;
    private const int Passes = 2;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(password, salt, MemoryKibibytes, Passes, HashBytes);
        return $"$argon2id$v=19$m={MemoryKibibytes},t={Passes},p=1${Encode(salt)}${Encode(hash)}";
    }

    public bool Verify(string password, string hash)
    {
        var parts = Format().Match(hash);
        if (!parts.Success)
        {
            throw new FormatException("The stored password hash is not an Argon2id hash with one lane.");
        }

        var expected = Decode(parts.Groups["hash"].Value);
        var actual = Derive(
            password, Decode(parts.Groups["salt"].Value), Number("memory"), Number("passes"), expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);

        int Number(string group) => int.Parse(parts.Groups[group].Value, CultureInfo.InvariantCulture);
    }

    private static byte[] Derive(string password, byte[] salt, int memory, int passes, int length) =>
        PasswordBasedKeyDerivationAlgorithm.Argon2id(new Argon2Parameters
        {
            DegreeOfParallelism = 1, // The only value libsodium supports.
            MemorySize = memory,
            NumberOfPasses = passes,
        }).DeriveBytes(Encoding.UTF8.GetBytes(password), salt, length);

    // The PHC string format uses base64 without padding.
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] Decode(string text) =>
        Convert.FromBase64String(text.PadRight((text.Length + 3) / 4 * 4, '='));

    [GeneratedRegex(
        @"^\$argon2id\$v=19\$m=(?<memory>\d{1,7}),t=(?<passes>\d{1,3}),p=1\$(?<salt>[A-Za-z0-9+/]+)\$(?<hash>[A-Za-z0-9+/]+)\z")]
    private static partial Regex Format();
}
