using Npgsql;

namespace ChatCore.Platform.Data;

/// <summary>data_epoch from PostgreSQL (data-model §2.4), read again after a while.</summary>
public sealed class DataEpochSource(NpgsqlDataSource dataSource, TimeProvider time)
{
    // It changes only when a backup is restored, and the processes are stopped for that (RB-07).
    private static readonly TimeSpan _maxAge = TimeSpan.FromSeconds(30);
    private volatile Reading? _last;

    public async ValueTask<int> GetAsync(CancellationToken cancellationToken)
    {
        if (_last is { } last && time.GetElapsedTime(last.At) < _maxAge)
        {
            return last.Epoch;
        }

        await using var command = dataSource.CreateCommand("SELECT data_epoch FROM platform.system_settings");
        var epoch = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
        _last = new Reading(epoch, time.GetTimestamp());
        return epoch;
    }

    private sealed record Reading(int Epoch, long At);
}
