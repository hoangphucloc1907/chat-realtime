using System.Text;
using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Tests;

/// <summary>FR-006: invisible characters and those that control the text direction, and the names that need some of them.</summary>
public sealed class DisplayNameTests
{
    [Theory]
    [InlineData("Nguyễn Thị Ánh")]
    [InlineData("O'Brien-Smith, Jr. №5")]
    [InlineData("山田太郎")]
    [InlineData("김민준")]
    [InlineData("สมชาย")]
    [InlineData("محمد عبد الله")]
    [InlineData("דוד בן־גוריון")]
    [InlineData("David דוד 5")]
    [InlineData("مُحَمَّد")] // With vowel signs.
    [InlineData("علی\u200Cرضا")] // Persian, spelled with a zero-width non-joiner.
    [InlineData("ශ\u0DCA\u200Dර\u0DD3")] // Sinhala Sri, spelled with a zero-width joiner.
    [InlineData("क\u094D\u200Cष")] // Devanagari.
    [InlineData("র\u200D\u09CDযান\u09CDডি")] // Bengali Randy: ra keeps its form with a joiner before the virama.
    [InlineData("ರ\u200D\u0CCDಕ")] // The same in Kannada.
    [InlineData("രാജന\u0D4D\u200D")] // Malayalam Rajan, in the older spelling with a joiner at the end.
    [InlineData("Ann 👋")]
    [InlineData("👋")]
    [InlineData("👩‍💻")]
    [InlineData("👩🏽‍🚀")]
    [InlineData("👨‍👩‍👧‍👦")]
    [InlineData("🏳️‍🌈")]
    [InlineData("❤️‍🔥")]
    [InlineData("🙂‍↔️")]
    [InlineData("🇻🇳")]
    [InlineData("1️⃣")]
    [InlineData("‼️ ℹ️ ©️ ✔︎")]
    [InlineData("🏴󠁧󠁢󠁳󠁣󠁴󠁿")] // Scotland, spelled with tag characters.
    [InlineData("\U0001FAEA")] // Emoji of Unicode 17, which .NET 10 does not know yet.
    [InlineData("👨\u200D\U0001FAEF\u200D👨")]
    public void Name_that_people_use_is_allowed(string name) => Assert.Null(Check(name));

    public static TheoryData<int> ForbiddenCharacters =>
    [
        0x0000, 0x0009, 0x000A, 0x007F, 0x0085, // Control characters.
        0x061C, 0x200E, 0x200F, 0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067, 0x2068, 0x2069, // Text direction.
        0x00AD, 0x034F, 0x115F, 0x1160, 0x17B4, 0x180B, 0x180E, 0x200B, 0x200C, 0x200D, 0x2060, 0x2064, 0x206F, 0x3164,
        0xFE00, 0xFE0E, 0xFE0F, 0xFEFF, 0xFFA0, 0xFFF9, 0x1D173, 0xE0001, 0xE0041, 0xE007F, 0xE0100, // Invisible.
        0x2028, 0x2029, 0x2800, 0x1D159, 0x13441, 0x13442,
        0xFDD0, 0xFDEF, 0xFFFF, 0x1FFFE, 0x10FFFF, // Never characters.
    ];

    [Theory]
    [MemberData(nameof(ForbiddenCharacters))]
    public void Invisible_character_is_refused_alone_and_anywhere_in_a_name(int codePoint)
    {
        var character = new Rune(codePoint).ToString();

        Assert.Equal(DisplayNameProblem.Forbidden, Check(character));
        Assert.Equal(DisplayNameProblem.Forbidden, Check(character + character));
        Assert.Equal(DisplayNameProblem.Forbidden, Check($"Ad{character}min"));
        Assert.Equal(DisplayNameProblem.Forbidden, Check($"{character}Admin"));
        Assert.Equal(DisplayNameProblem.Forbidden, Check($"Admin{character}"));
        Assert.Equal(DisplayNameProblem.Forbidden, Check($"דו{character}ד"));
    }

    [Theory]
    [InlineData("👩\u200D")] // Joins nothing.
    [InlineData("\u200D👩")]
    [InlineData("👩\u200D\u200D💻")]
    [InlineData("👩\u200Da")]
    [InlineData("👩\uFE0F\uFE0F")]
    [InlineData("1\uFE0F")] // Not a keycap.
    [InlineData("علی\u200C")]
    [InlineData("علی\u200C\u200Cرضا")]
    [InlineData("علی\u200Dرضا")]
    [InlineData("علی\u200Cx")]
    [InlineData("क\u200Dष")] // Not after a virama.
    [InlineData("क\u094D\u200C")] // Separates nothing.
    [InlineData("ক\u200D\u09CDয")] // Only ra has two forms.
    [InlineData("র\u200D\u09CD")]
    [InlineData("🏴\U000E0067\U000E0062")] // Not a flag that exists.
    [InlineData("👋\U000E0067\U000E0062\U000E0073\U000E0063\U000E0074\U000E007F")]
    public void Joiner_or_selector_without_effect_is_refused(string name) =>
        Assert.Equal(DisplayNameProblem.Forbidden, Check(name));

    [Theory]
    [InlineData("", DisplayNameProblem.Empty)]
    [InlineData(" \u00A0\u2003\u3000", DisplayNameProblem.Empty)]
    [InlineData("\u0301", DisplayNameProblem.NothingVisible)]
    [InlineData("\u0301 \u0302", DisplayNameProblem.NothingVisible)]
    public void Name_without_a_visible_character_is_refused(string name, object expected) =>
        Assert.Equal(expected, Check(name));

    [Fact]
    public void Length_counts_characters_after_normalizing()
    {
        Assert.Null(Check(new string('x', 64)));
        Assert.Equal(DisplayNameProblem.TooLong, Check(new string('x', 65)));
        Assert.Null(Check(string.Concat(Enumerable.Repeat("👋", 64))));
        Assert.Null(Check(string.Concat(Enumerable.Repeat("a\u0302\u0301", 64)))); // ấ, typed as three characters.
        Assert.Null(Check($"  {new string('x', 64)}  "));
    }

    [Theory]
    [InlineData("  Ann \u00A0 Lee\u3000", "Ann Lee")]
    [InlineData("A\u0301nh", "Ánh")]
    [InlineData("Ann", "Ann")]
    public void Spelling_that_nobody_can_see_is_unified(string name, string expected) =>
        Assert.Equal(expected, DisplayName.Normalize(name));

    [Fact]
    public void What_is_not_a_character_is_not_normalized()
    {
        Assert.Null(DisplayName.Normalize("a\uFFFE"));
        Assert.Null(DisplayName.Normalize("a\uD800")); // Half of a surrogate pair.
    }

    private static DisplayNameProblem? Check(string name) => DisplayName.Check(DisplayName.Normalize(name)!);
}
