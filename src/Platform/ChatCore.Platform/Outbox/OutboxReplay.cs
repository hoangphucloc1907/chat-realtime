using Npgsql;

namespace ChatCore.Platform.Outbox;

/// <summary>Publishes events again after Valkey has lost some of them (RB-06, FM-23).</summary>
public sealed class OutboxReplay(NpgsqlDataSource dataSource)
{
    /// <summary>
    /// Events published from <paramref name="from"/> until before <paramref name="until"/> become unpublished, and the
    /// relay does the rest. Safe to repeat: consumers skip events they have processed. Returns the number of events.
    /// </summary>
    public async Task<int> RunAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            UPDATE platform.outbox_events SET published_at = NULL
             WHERE published_at >= @from AND published_at < @until
            """);
        command.Parameters.AddWithValue("from", from.ToUniversalTime());
        command.Parameters.AddWithValue("until", until.ToUniversalTime());
        command.CommandTimeout = 300;
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
