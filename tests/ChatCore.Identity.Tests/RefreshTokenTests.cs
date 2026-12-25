using System.Security.Cryptography;
using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Tests;

/// <summary>ADR-0030: what a refresh token is, and what happens with each token of a session.</summary>
public sealed class RefreshTokenTests
{
    private static readonly byte[] _current = RefreshToken.Create().Hash;
    private static readonly byte[] _previous = RefreshToken.Create().Hash;
    private static readonly byte[] _older = RefreshToken.Create().Hash;

    [Theory]
    [InlineData(0, "Keep")]
    [InlineData(19.9, "Keep")]
    [InlineData(20, "Rotate")]
    [InlineData(2_000_000, "Rotate")]
    public void Current_token_is_replaced_once_it_is_20_seconds_old(double age, string expected) =>
        Assert.Equal(expected, Decide(_current, age));

    [Theory]
    [InlineData(0, "Repeat")]
    [InlineData(10, "Repeat")]
    [InlineData(10.1, "Reuse")]
    [InlineData(2_000_000, "Reuse")]
    public void Replaced_token_is_accepted_for_10_seconds(double age, string expected) =>
        Assert.Equal(expected, Decide(_previous, age));

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(100)]
    public void Older_token_is_never_accepted(double age) => Assert.Equal("Reuse", Decide(_older, age));

    [Fact]
    public void Tokens_of_a_session_share_only_the_family()
    {
        var first = RefreshToken.Create();
        var second = first.CreateNext();

        Assert.Equal(first.FamilyHash, second.FamilyHash);
        Assert.NotEqual(first.Hash, second.Hash);
        Assert.NotEqual(first.FamilyHash, RefreshToken.Create().FamilyHash);
    }

    [Fact]
    public void Next_token_can_be_read_only_with_the_one_it_replaces()
    {
        var first = RefreshToken.Create();
        var next = first.CreateNext();

        var stored = first.Seal(next);

        Assert.Equal(next.Reveal(), first.Open(stored).Reveal());
        // Not even with another token of the same session.
        Assert.ThrowsAny<CryptographicException>(() => first.CreateNext().Open(stored));
    }

    [Fact]
    public void Text_is_read_back_and_anything_else_is_no_token()
    {
        var text = RefreshToken.Create().Reveal();

        Assert.Equal(text, RefreshToken.Parse(text)!.Reveal());
        Assert.Null(RefreshToken.Parse(null));
        Assert.Null(RefreshToken.Parse(""));
        Assert.Null(RefreshToken.Parse(text[1..]));
        Assert.Null(RefreshToken.Parse(text + "A"));
        Assert.Null(RefreshToken.Parse("+" + text[1..]));
        Assert.Null(RefreshToken.Parse(new string(' ', text.Length)));
    }

    private static string Decide(byte[] presented, double age) =>
        RefreshRotation.Decide(presented, _current, _previous, TimeSpan.FromSeconds(age)).ToString();
}
