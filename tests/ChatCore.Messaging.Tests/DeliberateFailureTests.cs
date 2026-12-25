using ChatCore.Messaging.Domain;
using System.Globalization;

namespace ChatCore.Messaging.Tests;

/// <summary>TEMPORARY: proves that CI reports a failing test and unsorted usings. Reverted by the next commit.</summary>
public sealed class DeliberateFailureTests
{
    [Fact]
    public void Deliberate_failure() =>
        Assert.Equal("wrong", new ReadWindow(1, 2).ToString().ToString(CultureInfo.InvariantCulture));
}
