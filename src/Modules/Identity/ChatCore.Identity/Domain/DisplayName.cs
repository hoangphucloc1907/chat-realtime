using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace ChatCore.Identity.Domain;

internal enum DisplayNameProblem
{
    Empty,
    TooLong,

    /// <summary>A character that nobody sees, or that changes the direction of the text around it.</summary>
    Forbidden,

    /// <summary>Only combining marks and spaces.</summary>
    NothingVisible,
}

/// <summary>
/// The rule for display names, everywhere they are entered (FR-006; the choice is explained in message-flows F14). Refused
/// are the Unicode properties Bidi_Control and Default_Ignorable_Code_Point, control and format characters, and line and
/// paragraph separators. Joiners, variation selectors and tags are allowed only where they change what is displayed.
/// </summary>
internal static class DisplayName
{
    public const int MaxLength = 64;
    private const int ZeroWidthNonJoiner = 0x200C;
    private const int ZeroWidthJoiner = 0x200D;
    private const int TextStyle = 0xFE0E;
    private const int EmojiStyle = 0xFE0F;
    private const int Keycap = 0x20E3;

    /// <summary>
    /// Letters and symbols for every property, but blank according to NamesList.txt: Braille pattern blank, Egyptian
    /// hieroglyph full and half blank, musical symbol null notehead.
    /// </summary>
    private static readonly FrozenSet<int> _blank = new[] { 0x2800, 0x13441, 0x13442, 0x1D159 }.ToFrozenSet();

    /// <summary>
    /// Default_Ignorable_Code_Point without the format characters, which .NET knows; it does not know this property.
    /// scripts/tests/display-name.test.mjs compares the list with the Unicode data of Node.js.
    /// </summary>
    private static readonly (int First, int Last)[] _ignorable =
    [
        (0x034F, 0x034F), (0x115F, 0x1160), (0x17B4, 0x17B5), (0x180B, 0x180F), (0x2065, 0x2065), (0x3164, 0x3164),
        (0xFE00, 0xFE0F), (0xFFA0, 0xFFA0), (0xFFF0, 0xFFF8), (0xE0000, 0xE0FFF),
    ];

    /// <summary>The characters with the property Emoji that are neither symbols nor ASCII; the same test compares them.</summary>
    private static readonly FrozenSet<int> _emojiPunctuation = new[] { 0x203C, 0x2049, 0x2139, 0x3030, 0x303D }.ToFrozenSet();

    /// <summary>England, Scotland and Wales: the only emoji with tags (UTS #51, RGI_Emoji_Tag_Sequence).</summary>
    private static readonly string[] _tagFlags = [.. new[] { "gbeng", "gbsct", "gbwls" }.Select(ToTagFlag)];

    /// <summary>
    /// The form that is checked and stored: composed (NFC), and spaces as in RFC 8266 §2.1: one ordinary space between words,
    /// none around the name. Null when the text contains something that is not a character.
    /// </summary>
    public static string? Normalize(string text)
    {
        string composed;
        try
        {
            composed = text.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return null;
        }

        // Only spaces: tabs and line breaks are control characters, which are refused.
        var spaced = string.Concat(composed.Select(character =>
            char.GetUnicodeCategory(character) is UnicodeCategory.SpaceSeparator ? ' ' : character));
        return string.Join(' ', spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static DisplayNameProblem? Check(string normalizedName)
    {
        if (normalizedName.Length == 0)
        {
            return DisplayNameProblem.Empty;
        }

        if (normalizedName.EnumerateRunes().Count() > MaxLength)
        {
            return DisplayNameProblem.TooLong;
        }

        var untagged = _tagFlags.Aggregate(normalizedName, (name, flag) =>
            name.Replace(flag, "\U0001F3F4", StringComparison.Ordinal));
        var characters = untagged.EnumerateRunes().ToArray();
        for (var index = 0; index < characters.Length; index++)
        {
            if (IsInvisible(characters[index]) && !HasEffect(characters, index))
            {
                return DisplayNameProblem.Forbidden;
            }
        }

        return characters.Any(IsVisible) ? null : DisplayNameProblem.NothingVisible;
    }

    private static bool IsInvisible(Rune character) =>
        Rune.GetUnicodeCategory(character) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || _blank.Contains(character.Value) || IsNoncharacter(character)
        || _ignorable.Any(range => character.Value >= range.First && character.Value <= range.Last);

    /// <summary>The 66 code points that Unicode never assigns.</summary>
    private static bool IsNoncharacter(Rune character) =>
        character.Value is >= 0xFDD0 and <= 0xFDEF || (character.Value & 0xFFFE) == 0xFFFE;

    private static bool IsVisible(Rune character) =>
        Rune.IsLetterOrDigit(character) || Rune.IsPunctuation(character) || Rune.IsSymbol(character)
        || Rune.IsNumber(character) || IsNewer(character);

    /// <summary>
    /// Added to Unicode after this version of .NET, such as the emoji of the latest phones. Those that will be invisible are
    /// already in the ranges above, because Unicode reserves them.
    /// </summary>
    private static bool IsNewer(Rune character) =>
        Rune.GetUnicodeCategory(character) is UnicodeCategory.OtherNotAssigned;

    private static bool HasEffect(Rune[] characters, int index) => characters[index].Value switch
    {
        // Also at the end: older Malayalam texts write final consonants like this.
        ZeroWidthJoiner => IsVirama(At(characters, index - 1)) || IsAfterRa(characters, index)
            || IsBetweenEmoji(characters, index),
        ZeroWidthNonJoiner => IsVirama(At(characters, index - 1)) && Rune.IsLetter(At(characters, index + 1))
            || IsBetweenArabicLetters(characters, index),
        TextStyle or EmojiStyle => IsStyled(At(characters, index - 1), At(characters, index + 1)),
        _ => false,
    };

    /// <summary>0 outside the text.</summary>
    private static Rune At(Rune[] characters, int index) =>
        index >= 0 && index < characters.Length ? characters[index] : default;

    /// <summary>
    /// The sign that joins two consonants, in the scripts of India (always the same place in their blocks) and in Sinhala
    /// (RFC 5892 appendix A).
    /// </summary>
    private static bool IsVirama(Rune character) =>
        character.Value is >= 0x0900 and <= 0x0D7F && (character.Value & 0x7F) == 0x4D || character.Value == 0x0DCA;

    /// <summary>
    /// In Bengali and Kannada, ra + joiner + virama + consonant keeps the form of ra (Unicode Standard, chapter 12). RFC 5892
    /// does not know this.
    /// </summary>
    private static bool IsAfterRa(Rune[] characters, int joiner) =>
        (At(characters, joiner - 1).Value, At(characters, joiner + 1).Value) is (0x09B0, 0x09CD) or (0x0CB0, 0x0CCD)
        && Rune.IsLetter(At(characters, joiner + 2));

    /// <summary>A sequence such as woman + joiner + laptop; the first may have a skin tone and a selector (UTS #51).</summary>
    private static bool IsBetweenEmoji(Rune[] characters, int joiner)
    {
        var before = joiner - 1;
        while (At(characters, before).Value is EmojiStyle or (>= 0x1F3FB and <= 0x1F3FF))
        {
            before--;
        }

        return IsEmoji(At(characters, before)) && IsEmoji(At(characters, joiner + 1));
    }

    /// <summary>
    /// Persian, Urdu and others separate letters with it that would otherwise be connected. RFC 5892 allows it only after
    /// letters that connect, for which .NET has no data.
    /// </summary>
    private static bool IsBetweenArabicLetters(Rune[] characters, int index)
    {
        var before = index - 1;
        while (Rune.GetUnicodeCategory(At(characters, before)) is UnicodeCategory.NonSpacingMark)
        {
            before--;
        }

        return IsArabicLetter(At(characters, before)) && IsArabicLetter(At(characters, index + 1));
    }

    private static bool IsArabicLetter(Rune character) =>
        character.Value is (>= 0x0600 and <= 0x06FF) or (>= 0x0750 and <= 0x077F) or (>= 0x08A0 and <= 0x08FF)
        && Rune.GetUnicodeCategory(character) is UnicodeCategory.OtherLetter;

    /// <summary>A selector chooses between text and emoji; after a digit, # or * only as a part of a keycap.</summary>
    private static bool IsStyled(Rune before, Rune after) =>
        IsEmoji(before) || (before.Value is '#' or '*' or (>= '0' and <= '9') && after.Value == Keycap);

    /// <summary>Every emoji except those of ASCII, and other symbols, for which the difference does not matter.</summary>
    private static bool IsEmoji(Rune character) =>
        Rune.GetUnicodeCategory(character) is UnicodeCategory.OtherSymbol
        || (Rune.GetUnicodeCategory(character) is UnicodeCategory.MathSymbol && !character.IsAscii)
        || _emojiPunctuation.Contains(character.Value) || IsNewer(character);

    private static string ToTagFlag(string region)
    {
        const int Tags = 0xE0000;
        const int CancelTag = 0xE007F;
        return "\U0001F3F4" + string.Concat(region.Select(letter => new Rune(Tags + letter))) + new Rune(CancelTag);
    }
}
