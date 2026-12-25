using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Tests;

/// <summary>BR-001.</summary>
public sealed class UsernameTests
{
    [Theory]
    [InlineData("abc", true)]
    [InlineData("ngoc.anh_99", true)]
    [InlineData("a..b", true)] // Allowed by BR-001.
    [InlineData("abcdefghijklmnopqrstuvwxyz012345", true)] // 32
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456", false)]
    [InlineData("ab", false)]
    [InlineData(".abc", false)]
    [InlineData("abc.", false)]
    [InlineData("Abc", false)]
    [InlineData("ánh", false)]
    [InlineData("a b", false)]
    [InlineData("abc\n", false)]
    [InlineData("", false)]
    public void Username_follows_BR001(string value, bool isValid) => Assert.Equal(isValid, Username.IsValid(value));
}
