using ChatCore.Platform.Realtime;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using StackExchange.Redis;

namespace ChatCore.Platform.Data;

/// <summary>
/// Copies data_epoch from PostgreSQL to Valkey, where the gateways read it for hello_ok (data-model §4). Repeated,
/// because Valkey may lose the key.
/// </summary>
internal sealed partial class DataEpochPublisher(
    DataEpochSource source,
    IConnectionMultiplexer valkey,
    TimeProvider time,
    ILogger<DataEpochPublisher> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _retry = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = _interval;
            try
            {
                await valkey.GetDatabase().StringSetAsync(
                    GatewayKeys.DataEpoch, await source.GetAsync(stoppingToken));
            }
            catch (Exception exception) when (exception is NpgsqlException or RedisException or TimeoutException)
            {
                LogFailed(logger, exception);
                wait = _retry;
            }

            await Task.Delay(wait, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    [LoggerMessage(LogLevel.Warning, "The data epoch could not be published; trying again")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
