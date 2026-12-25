using ChatCore.Identity.Domain;

namespace ChatCore.Identity.Tests;

public sealed class EmailAddressTests
{
    [Theory]
    [InlineData("a@example.com")]
    [InlineData("Nguyen.Van-A+tag@mail.example.co.uk")]
    [InlineData("o'neil@example.com")]
    public void Usual_address_is_valid(string address) => Assert.True(EmailAddress.IsValid(address));

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("@example.com")]
    [InlineData("a@")]
    [InlineData("a@localhost")]
    [InlineData("a@b@example.com")]
    [InlineData("a b@example.com")]
    [InlineData(" a@example.com")]
    [InlineData("a@example.com\n")]
    [InlineData("a@example.com,b@example.com")]
    [InlineData("A <a@example.com>")]
    [InlineData(".a@example.com")]
    [InlineData("a..b@example.com")]
    [InlineData("a.@example.com")]
    [InlineData("a@-example.com")]
    [InlineData("a@example..com")]
    [InlineData("tên@example.com")]
    public void Anything_else_is_not(string address) => Assert.False(EmailAddress.IsValid(address));

    [Fact]
    public void Length_is_limited()
    {
        Assert.True(EmailAddress.IsValid(new string('a', 64) + "@example.com"));
        Assert.False(EmailAddress.IsValid(new string('a', 65) + "@example.com"));
        Assert.False(EmailAddress.IsValid("a@" + string.Concat(Enumerable.Repeat("example.", 32)) + "com"));
    }
}
