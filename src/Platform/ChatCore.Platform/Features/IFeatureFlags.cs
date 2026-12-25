namespace ChatCore.Platform.Features;

/// <summary>
/// Port for feature flags (extensibility §1). Flags are listed in environments-and-config §5 and set with
/// <c>Features__{flag}</c>; an unknown flag is off.
/// </summary>
public interface IFeatureFlags
{
    ValueTask<bool> IsEnabledAsync(string flag, CancellationToken cancellationToken);
}
