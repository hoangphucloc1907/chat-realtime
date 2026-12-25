namespace ChatCore.Messaging.Domain;

/// <summary>
/// The size of content as PostgreSQL prints it from jsonb, which is what the limit of 16 KiB applies to (BR-009 and the
/// CHECK constraint of messaging.messages).
/// </summary>
internal static class ContentSize
{
    public const int Max = 16 * 1024;

    public static int OfTextBlock(string text) => """[{"text": "", "type": "text"}]""".Length + OfString(text);

    private static int OfString(string text)
    {
        var size = 0;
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
}
