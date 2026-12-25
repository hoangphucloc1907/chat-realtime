using System.Text.Json;

namespace ChatCore.Messaging.Domain;

/// <summary>
/// What PostgreSQL makes of a JSON value in a jsonb column. Checked before the transaction, so that a value it refuses
/// is an answer to the client and not an error of the database.
/// </summary>
internal static class JsonbText
{
    /// <summary>
    /// Far below the 64 levels System.Text.Json writes by default, because answers and frames put the value a few levels
    /// deeper. A message that can be stored must also be deliverable.
    /// </summary>
    private const int MaxDepth = 16;

    /// <summary>
    /// The JSON Pointer of the first value that cannot be stored or sent: the character U+0000 and half of a surrogate
    /// pair, which jsonb refuses; numbers with an exponent, which it writes out (1e100000 has 100,000 digits); and more
    /// levels than <see cref="MaxDepth"/>.
    /// </summary>
    public static string? FindUnstorable(JsonElement value, string pointer, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            return pointer;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return IsStorable(() => value.GetString()!) ? null : pointer;
            case JsonValueKind.Number:
                return value.GetRawText().AsSpan().ContainsAny('e', 'E') ? pointer : null;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (FindUnstorable(item, $"{pointer}/{index++}", depth + 1) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (!IsStorable(() => property.Name))
                    {
                        return pointer;
                    }

                    var name = property.Name.Replace("~", "~0", StringComparison.Ordinal)
                        .Replace("/", "~1", StringComparison.Ordinal);
                    if (FindUnstorable(property.Value, $"{pointer}/{name}", depth + 1) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>The length in bytes of the value as jsonb prints it, to which the limits of BR-009 apply.</summary>
    public static int SizeOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => SizeOf(value.GetString()!),
        // [a, b] and {"k": v, "l": w}
        JsonValueKind.Array => 2 + Separators(value.GetArrayLength()) + value.EnumerateArray().Sum(SizeOf),
        JsonValueKind.Object => 2 + Separators(value.EnumerateObject().Count())
            + value.EnumerateObject().Sum(property => SizeOf(property.Name) + 2 + SizeOf(property.Value)),
        _ => value.GetRawText().Length,
    };

    private static int Separators(int items) => 2 * Math.Max(items - 1, 0);

    private static int SizeOf(string text)
    {
        var size = 2;
        foreach (var rune in text.EnumerateRunes())
        {
            size += rune.Value switch
            {
                '"' or '\\' or '\b' or '\f' or '\n' or '\r' or '\t' => 2,
                < ' ' => 6, // \u001f
                _ => rune.Utf8SequenceLength,
            };
        }

        return size;
    }

    private static bool IsStorable(Func<string> read)
    {
        try
        {
            return !read().Contains('\0', StringComparison.Ordinal);
        }
        catch (InvalidOperationException)
        {
            return false; // Half of a surrogate pair.
        }
    }
}
