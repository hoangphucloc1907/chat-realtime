using System.Buffers;
using System.Text;

namespace ChatCore.Media.Domain;

/// <summary>
/// The files that may be uploaded (BR-012), recognised by their content: the name and the declared type are only what
/// somebody claims (TH-06).
/// </summary>
internal static class FileTypes
{
    public const long MaxBytes = 25 * 1024 * 1024;

    /// <summary>So much from the beginning is enough to recognise a file.</summary>
    public const int HeadBytes = 8 * 1024;

    public const string Zip = "application/zip";
    public const string Text = "text/plain";
    private const string Csv = "text/csv";
    private const string Office = "application/vnd.openxmlformats-officedocument.";

    /// <summary>
    /// An Office document is a ZIP archive, and only the names in it say which kind. The main part may have a number, as in
    /// <c>word/document2.xml</c>.
    /// </summary>
    private static readonly (string Mime, byte[] Name)[] _officeParts =
    [
        (Office + "wordprocessingml.document", "word/document"u8.ToArray()),
        (Office + "spreadsheetml.sheet", "xl/workbook"u8.ToArray()),
        (Office + "presentationml.presentation", "ppt/presentation"u8.ToArray()),
    ];

    private static readonly HashSet<string> _images = ["image/jpeg", "image/png", "image/webp", "image/gif"];

    private static readonly HashSet<string> _allowed =
        [.. _images, "application/pdf", Zip, Text, Csv, .. _officeParts.Select(part => part.Mime)];

    // Tab, line feed, form feed and carriage return are the only control characters of a text.
    private static readonly SearchValues<byte> _notText =
        SearchValues.Create([.. Enumerable.Range(0, 0x20).Select(value => (byte)value).Except("\t\n\f\r"u8.ToArray()), 0x7F]);

    private static readonly SearchValues<char> _notTextCharacters = SearchValues.Create(
        [.. Enumerable.Range(0, 0x20).Select(value => (char)value).Except("\t\n\f\r"), '\u007F', '\uFFFD', '\uFFFE', '\uFFFF']);

    /// <summary>The allowed type that somebody declares, in its usual spelling; null for any other.</summary>
    public static string? FindAllowed(string declared)
    {
        var mime = declared.Split(';')[0].Trim().ToLowerInvariant() switch
        {
            "image/jpg" => "image/jpeg",
            "application/x-zip-compressed" => Zip, // Browsers on Windows.
            var other => other,
        };
        return _allowed.Contains(mime) ? mime : null;
    }

    public static bool IsImage(string mime) => _images.Contains(mime);

    public static bool IsZip(ReadOnlySpan<byte> head) =>
        head.StartsWith("PK\u0003\u0004"u8) || head.StartsWith("PK\u0005\u0006"u8);

    /// <summary>The type of a file that is no archive; null when it is none of the allowed ones.</summary>
    public static string? Detect(ReadOnlySpan<byte> head) => head switch
    {
        _ when head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) => "image/jpeg",
        _ when head.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]) => "image/png",
        _ when head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8) => "image/gif",
        _ when head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) => "image/webp",
        _ when head.StartsWith("%PDF-"u8) => "application/pdf",
        _ when IsText(head) => Text,
        _ => null,
    };

    /// <summary>
    /// The type of an archive from the list of its files. Null for an Office document with macros: it would be another type,
    /// which is not allowed.
    /// </summary>
    /// <param name="directory">The list of files.</param>
    /// <param name="isCut">There may be macros in the rest.</param>
    public static string? DetectArchive(ReadOnlySpan<byte> directory, bool isCut)
    {
        foreach (var (mime, name) in _officeParts)
        {
            if (HasMainPart(directory, name))
            {
                return isCut || directory.IndexOf("vbaProject.bin"u8) >= 0 ? null : mime;
            }
        }

        return Zip;
    }

    /// <summary>Whether a file of the type <paramref name="detected"/> may have been declared as this.</summary>
    public static bool IsAs(string declared, string? detected) =>
        declared == detected
        || (declared == Csv && detected == Text)
        || (declared == Zip && _officeParts.Any(part => part.Mime == detected));

    private static bool HasMainPart(ReadOnlySpan<byte> directory, ReadOnlySpan<byte> name)
    {
        for (var found = directory.IndexOf(name); found >= 0; found = directory.IndexOf(name))
        {
            directory = directory[(found + name.Length)..];
            if (directory.TrimStart("0123456789"u8).StartsWith(".xml"u8))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsText(ReadOnlySpan<byte> head) =>
        head.StartsWith(Encoding.Unicode.Preamble) ? IsUtf16(head, isBigEndian: false)
        : head.StartsWith(Encoding.BigEndianUnicode.Preamble) ? IsUtf16(head, isBigEndian: true)
        : head.IndexOfAny(_notText) < 0;

    private static bool IsUtf16(ReadOnlySpan<byte> head, bool isBigEndian)
    {
        // The end of the head may cut a character into halves.
        var isWhole = head.Length < HeadBytes;
        if (isWhole && head.Length % 2 != 0)
        {
            return false;
        }

        var text = new char[head.Length / 2];
        new UnicodeEncoding(isBigEndian, byteOrderMark: false).GetChars(head[..(text.Length * 2)], text);
        // The decoder writes U+FFFD for halves of pairs, which no real text contains by itself this often.
        var end = !isWhole && text[^1] == '\uFFFD' ? text.Length - 1 : text.Length;
        return !text.AsSpan(0, end).ContainsAny(_notTextCharacters);
    }
}
