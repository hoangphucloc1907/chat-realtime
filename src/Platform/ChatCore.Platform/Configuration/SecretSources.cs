using Microsoft.Extensions.Configuration;

namespace ChatCore.Platform.Configuration;

/// <summary>Creates the secret source for code that runs without the service container.</summary>
public static class SecretSources
{
    public static ISecretSource FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new FileSecretSource(configuration[FileSecretSource.PathKey] ?? FileSecretSource.DefaultPath);
    }
}
