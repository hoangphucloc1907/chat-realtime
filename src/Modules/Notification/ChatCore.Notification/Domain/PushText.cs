using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ChatCore.Notification.Domain;

/// <param name="IsGroup">Or a 1-1.</param>
/// <param name="ConversationName">Of the group, or of the other person.</param>
/// <param name="SenderName">Who wrote the newest message.</param>
/// <param name="UnreadCount">How many messages of this conversation the person has not read.</param>
/// <param name="Type">Of the newest message.</param>
/// <param name="Content">Of the newest message, as it is stored.</param>
/// <param name="Fallback">For a type that is not known here (FR-049).</param>
internal sealed record PushSubject(
    bool IsGroup,
    string ConversationName,
    string SenderName,
    long UnreadCount,
    string Type,
    JsonElement Content,
    string Fallback);

/// <summary>The words of a notification, in the language of the person who gets it (design.md §4).</summary>
internal readonly record struct PushText(string Title, string Body)
{
    private const string Product = "chat-core"; // OQ-031; web/src/shared/brand.ts has the same.

    /// <summary>More than any system shows. Counted in what people see as one character.</summary>
    private const int MaxLength = 300;

    /// <summary>
    /// As they are written into the payload. The encrypted body has at most 4,096 bytes (RFC 8291), 103 of them for the
    /// encryption; the tag and the names of the fields need fewer than 100.
    /// </summary>
    private const int MaxBodyBytes = 3_000;
    private const int MaxTitleBytes = 700;
    private const int ManyUnread = 99; // BR-013

    public static PushText For(PushSubject it, bool isVietnamese, bool quotesMessages)
    {
        var count = it.UnreadCount > ManyUnread
            ? "99+" : Math.Max(1, it.UnreadCount).ToString(CultureInfo.InvariantCulture);
        var isOne = it.UnreadCount <= 1;
        if (!quotesMessages)
        {
            // Nothing of the message, and in a group not even who wrote it (TH-18).
            return new PushText(Product, Cut((isVietnamese, it.IsGroup, isOne) switch
            {
                (true, false, true) => $"Tin nhắn mới từ {it.ConversationName}",
                (true, false, false) => $"{count} tin nhắn mới từ {it.ConversationName}",
                (true, true, true) => $"Tin nhắn mới trong {it.ConversationName}",
                (true, true, false) => $"{count} tin nhắn mới trong {it.ConversationName}",
                (false, false, true) => $"New message from {it.ConversationName}",
                (false, false, false) => $"{count} new messages from {it.ConversationName}",
                (false, true, true) => $"New message in {it.ConversationName}",
                (false, true, false) => $"{count} new messages in {it.ConversationName}",
            }, MaxBodyBytes));
        }

        var said = Describe(it, isVietnamese);
        var name = Cut(it.ConversationName, MaxTitleBytes);
        return new PushText(
            isOne ? name : name + (isVietnamese ? $" · {count} tin mới" : $" · {count} new"),
            Cut(it.IsGroup ? $"{it.SenderName}: {said}" : said, MaxBodyBytes));
    }

    private static string Describe(PushSubject it, bool isVietnamese)
    {
        var text = "";
        JsonElement? file = null;
        foreach (var block in it.Content.ValueKind is JsonValueKind.Array ? it.Content.EnumerateArray() : default)
        {
            switch (Text(block, "type"))
            {
                case "text":
                    text = Text(block, "text") ?? text;
                    break;
                case "attachment":
                    file = block.TryGetProperty("info", out var info) ? info : null;
                    break;
                default:
                    break;
            }
        }

        var picture = isVietnamese ? "Ảnh" : "Picture";
        return it.Type switch
        {
            "text" when text.Length > 0 => text,
            "media" => text.Length > 0 ? $"{picture}: {text}" : picture,
            "file" when file is { } info && Text(info, "name") is { Length: > 0 } name => name,
            _ => it.Fallback.Length > 0 ? it.Fallback : isVietnamese ? "Tin nhắn mới" : "New message",
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind is JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// Between two characters as people see them, never within one: an emoji of several parts or a letter with its marks
    /// stays whole. One that is larger than the limit alone is left out.
    /// </summary>
    internal static string Cut(string text, int maxBytes)
    {
        const string Ellipsis = "…";
        var elements = StringInfo.GetTextElementEnumerator(text);
        var (bytes, length) = (0, 0);
        var end = 0; // Up to here it fits together with the ellipsis.
        var limit = maxBytes - SizeOf(Ellipsis);
        while (elements.MoveNext())
        {
            bytes += SizeOf(elements.GetTextElement());
            length++;
            if (length > MaxLength || bytes > maxBytes)
            {
                return text[..end] + Ellipsis;
            }

            if (length < MaxLength && bytes <= limit)
            {
                end = elements.ElementIndex + elements.GetTextElement().Length;
            }
        }

        return text;
    }

    /// <summary>In JSON, where a quotation mark or a line break is longer than in the text.</summary>
    private static int SizeOf(string text) =>
        JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).EncodedUtf8Bytes.Length;
}
