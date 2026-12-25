using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Platform.Configuration;

/// <summary>What this process runs; every role uses the same image (ADR-0002).</summary>
public enum AppRole
{
    Api,
    Gateway,
    Worker,
}

public static class AppRoleConfiguration
{
    public const string Key = "APP_ROLE";

    /// <summary>The role decides what is registered, so it is read before the services are built.</summary>
    public static AppRole GetAppRole(this IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[Key] switch
        {
            "api" => AppRole.Api,
            "gateway" => AppRole.Gateway,
            "worker" => AppRole.Worker,
            _ => throw new OptionsValidationException(
                Key, typeof(AppRole), [$"{Key} must be one of: api, gateway, worker."]),
        };
    }
}
