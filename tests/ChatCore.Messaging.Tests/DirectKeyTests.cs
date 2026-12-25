using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Tests;

/// <summary>INV-14: the key of a pair does not depend on who opens the conversation.</summary>
public sealed class DirectKeyTests
{
    [Theory]
    [InlineData("0193b0d1-1111-7aaa-8bbb-ccccdddd0001", "0193b0d1-1111-7aaa-8bbb-ccccdddd0002")]
    [InlineData("0193b0d1-1111-7aaa-8bbb-ccccdddd0001", "f193b0d1-1111-7aaa-8bbb-ccccdddd0001")]
    [InlineData("9193b0d1-1111-7aaa-8bbb-ccccdddd0001", "a193b0d1-1111-7aaa-8bbb-ccccdddd0001")]
    public void Key_is_the_smaller_and_the_larger_id_in_any_order(string smaller, string larger)
    {
        var expected = $"{smaller}:{larger}";

        Assert.Equal(expected, DirectKey.For(Guid.Parse(smaller), Guid.Parse(larger)));
        Assert.Equal(expected, DirectKey.For(Guid.Parse(larger), Guid.Parse(smaller)));
    }
}
