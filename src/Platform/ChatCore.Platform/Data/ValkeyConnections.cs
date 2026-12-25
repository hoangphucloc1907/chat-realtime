using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace ChatCore.Platform.Data;

/// <summary>
/// Opens connections with the configured address and secret. Everything shares the singleton
/// <see cref="IConnectionMultiplexer"/>; only code that blocks its connection opens one of its own.
/// </summary>
public sealed class ValkeyConnections(IOptions<RedisOptions> options, ISecretSource secrets)
{
    public IConnectionMultiplexer Connect(Action<ConfigurationOptions>? configure = null)
    {
        var configuration = ConfigurationOptions.Parse(options.Value.Configuration);
        configuration.Password = secrets.Find(RedisOptions.PasswordSecret);
        // Start without Valkey and connect in the background; readiness reports the state.
        configuration.AbortOnConnectFail = false;
        configuration.ConnectRetry = 1;
        // While disconnected, fail at once instead of queueing commands until they time out (CG-08).
        configuration.BacklogPolicy = BacklogPolicy.FailFast;
        // No LoggerFactory: while Valkey is down the client logs several errors per second, and readiness and the
        // callers already report it.
        configure?.Invoke(configuration);
        return ConnectionMultiplexer.Connect(configuration);
    }
}
