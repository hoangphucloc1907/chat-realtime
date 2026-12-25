using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ChatCore.Platform.Outbox;

/// <summary>
/// Wakes the relay with NOTIFY shortly after events were written, once for all events of that moment. Not in the
/// transactions that write them: PostgreSQL lets only one transaction with a NOTIFY commit at a time in the whole
/// server, which cut the write throughput to a twelfth in a measurement (32 connections, PostgreSQL 18.7). A
/// transaction that commits later than the signal is found by the relay's periodic read.
/// </summary>
internal sealed partial class OutboxSignal(NpgsqlDataSource dataSource, TimeProvider time, ILogger<OutboxSignal> logger)
    : BackgroundService
{
    public const string Channel = "outbox";

    // Long enough for the transaction that has just written an event to commit.
    private static readonly TimeSpan _delay = TimeSpan.FromMilliseconds(20);
    private readonly SemaphoreSlim _raised = new(0, 1);

    public void Raise()
    {
        try
        {
            _raised.Release();
        }
        catch (SemaphoreFullException)
        {
            // A signal is due already.
        }
    }

    public override void Dispose()
    {
        _raised.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _raised.WaitAsync(stoppingToken);
                await Task.Delay(_delay, time, stoppingToken);
                await using var command = dataSource.CreateCommand($"NOTIFY {Channel}");
                await command.ExecuteNonQueryAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (NpgsqlException exception)
            {
                LogFailed(logger, exception);
            }
        }
    }

    [LoggerMessage(LogLevel.Warning, "The outbox relay could not be woken; it finds the events by itself")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
