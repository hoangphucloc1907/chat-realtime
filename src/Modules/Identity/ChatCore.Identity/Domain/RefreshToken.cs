using System.Buffers.Text;
using System.Security.Cryptography;

namespace ChatCore.Identity.Domain;

/// <summary>
/// A refresh token (ADR-0013 §3, ADR-0030): 256 random bits that all tokens of a session share, the family, and 256 of its
/// own. The family finds the session, so any earlier token of it is recognised, however old, without a list of them. Only
/// hashes are stored.
/// </summary>
internal sealed class RefreshToken
{
    private const int PartBytes = 32;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;
    private readonly byte[] _bytes;

    private RefreshToken(byte[] bytes) => _bytes = bytes;

    public byte[] Hash => SHA256.HashData(_bytes);

    public byte[] FamilyHash => SHA256.HashData(Family);

    private ReadOnlySpan<byte> Family => _bytes.AsSpan(0, PartBytes);

    /// <summary>The first token of a session.</summary>
    public static RefreshToken Create() => new(RandomNumberGenerator.GetBytes(2 * PartBytes));

    /// <summary>The token that replaces this one.</summary>
    public RefreshToken CreateNext() => new([.. Family, .. RandomNumberGenerator.GetBytes(PartBytes)]);

    /// <summary>Null when the text cannot be a token.</summary>
    public static RefreshToken? Parse(string? text)
    {
        if (text is null || text.Length != Base64Url.GetEncodedLength(2 * PartBytes) || !Base64Url.IsValid(text))
        {
            return null;
        }

        var bytes = Base64Url.DecodeFromChars(text);
        return bytes.Length == 2 * PartBytes ? new RefreshToken(bytes) : null;
    }

    /// <summary>
    /// Encrypts the token that replaces this one, so that the database can keep it for a request that repeats this one:
    /// reading it takes this token, of which the database has only the hash.
    /// </summary>
    public byte[] Seal(RefreshToken next)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var cipher = new byte[next._bytes.Length];
        var tag = new byte[TagBytes];
        using var aes = new AesGcm(DeriveKey(), TagBytes);
        aes.Encrypt(nonce, next._bytes, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    /// <exception cref="CryptographicException">It was not sealed with this token.</exception>
    public RefreshToken Open(ReadOnlySpan<byte> sealedNext)
    {
        var bytes = new byte[2 * PartBytes];
        using var aes = new AesGcm(DeriveKey(), TagBytes);
        aes.Decrypt(
            sealedNext[..NonceBytes],
            sealedNext[(NonceBytes + TagBytes)..],
            sealedNext.Slice(NonceBytes, TagBytes),
            bytes);
        return new RefreshToken(bytes);
    }

    /// <summary>The value of the cookie. Not ToString, so that nothing writes it by accident.</summary>
    public string Reveal() => Base64Url.EncodeToString(_bytes);

    private byte[] DeriveKey() =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, _bytes, PartBytes, info: "chat-core refresh token successor"u8.ToArray());
}
