using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Platform.Paging;

/// <summary>
/// Makes page cursors that clients can only pass back (api-guidelines §5): the position plus a signature. The signature
/// covers what the cursor belongs to, so one of another user or another list is refused as well.
/// </summary>
public sealed class CursorProtector(ISecretSource secrets)
{
    private const int SignatureLength = 16;
    private const int MaxLength = 512; // Cursor in common.schema.json
    private readonly Lazy<byte[]> _key = new(() => Encoding.UTF8.GetBytes(secrets.Find(CursorOptions.Secret)
        ?? throw new InvalidOperationException($"The secret {CursorOptions.Secret} is missing.")));

    /// <param name="context">What the cursor belongs to, for example the list and the user.</param>
    /// <param name="position">Not secret: the client can read it, but not change it.</param>
    public string Protect(string context, ReadOnlySpan<byte> position) =>
        Base64Url.EncodeToString([.. position, .. Sign(context, position)]);

    /// <summary>Null when the cursor was not made by <see cref="Protect"/> with the same context.</summary>
    public byte[]? Read(string context, string cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        if (cursor.Length > MaxLength || !Base64Url.IsValid(cursor))
        {
            return null;
        }

        var bytes = Base64Url.DecodeFromChars(cursor);
        // The decoder ignores white space and unused bits. Only the text that Protect returned counts, so that one page
        // has one cursor.
        if (bytes.Length <= SignatureLength || Base64Url.EncodeToString(bytes) != cursor)
        {
            return null;
        }

        var position = bytes.AsSpan(..^SignatureLength);
        return CryptographicOperations.FixedTimeEquals(bytes.AsSpan(^SignatureLength..), Sign(context, position))
            ? position.ToArray()
            : null;
    }

    private byte[] Sign(string context, ReadOnlySpan<byte> position)
    {
        var name = Encoding.UTF8.GetBytes(context);
        // The length in front keeps context and position apart.
        byte[] text = [.. BitConverter.GetBytes(name.Length), .. name, .. position];
        return HMACSHA256.HashData(_key.Value, text)[..SignatureLength];
    }
}

internal sealed class CursorOptions
{
    public const string Secret = "cursor_hmac_key";
}

internal sealed class CursorOptionsValidator(ISecretSource secrets) : IValidateOptions<CursorOptions>
{
    private const int MinLength = 32;

    public ValidateOptionsResult Validate(string? name, CursorOptions options) =>
        secrets.Find(CursorOptions.Secret) is { Length: >= MinLength }
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(
                $"The secret {CursorOptions.Secret} is missing, not readable, or shorter than {MinLength} characters.");
}
