using ChatCore.Platform.Features;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.Host.Tests;

public sealed class FeatureFlagTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData(null, false)]
    public async Task Flag_follows_the_configuration_and_is_off_when_unknown(string? value, bool expected)
    {
        using var host = new TestHost("api", overrides: ("Features:messages.edit", value));
        var flags = host.Services.GetRequiredService<IFeatureFlags>();

        var enabled = await flags.IsEnabledAsync("messages.edit", TestContext.Current.CancellationToken);

        Assert.Equal(expected, enabled);
    }
}
