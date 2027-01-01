using Npgsql;

namespace ChatCore.Platform.Outbox;

/// <summary>Publishes events again after Valkey has lost some of them (RB-06, FM-23).</summary>
public sealed class OutboxReplay(NpgsqlDataSource dataSource)
{
    /// <summary>Everything that is replayed goes back to Valkey at once, whose memory is planned for one day (ADR-0032).</summary>
    public static readonly TimeSpan MaxInterval = TimeSpan.FromHours(24);

    /// <summary>
    /// Events published from <paramref name="from"/> until before <paramref name="until"/> become unpublished, and the
    /// relay does the rest. Safe to repeat: consumers skip events they have processed. Returns the number of events.
    /// </summary>
    public async Task<int> RunAsync(DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken)
    {
        if (from >= until)
        {
            throw new OutboxReplayRefusedException(
                "The start of the interval must be earlier than its end. Nothing was changed.");
        }

        if (until - from > MaxInterval)
        {
            throw new OutboxReplayRefusedException(
                "At most 24 hours can be replayed at once. Nothing was changed. Replay the interval in parts of 24 hours or "
                + "less, and follow RB-06 before each further part: the consumers must have caught up, and Valkey needs room.");
        }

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

/// <summary>The interval cannot be replayed; the message says what to do. Nothing was changed.</summary>
public sealed class OutboxReplayRefusedException(string message) : Exception(message);
