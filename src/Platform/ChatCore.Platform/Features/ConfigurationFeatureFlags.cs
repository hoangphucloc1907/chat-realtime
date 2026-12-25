using Microsoft.FeatureManagement;

namespace ChatCore.Platform.Features;

internal sealed class ConfigurationFeatureFlags(IVariantFeatureManager manager) : IFeatureFlags
{
    public ValueTask<bool> IsEnabledAsync(string flag, CancellationToken cancellationToken) =>
        manager.IsEnabledAsync(flag, cancellationToken);
}
