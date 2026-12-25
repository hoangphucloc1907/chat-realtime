using Npgsql;

namespace ChatCore.Platform.Events;

/// <summary>Which events each consumer has completed (platform.processed_events).</summary>
internal sealed class ProcessedEvents(NpgsqlDataSource dataSource)
{
    /// <summary>Throws while the table cannot be read.</summary>
    public Task CheckAsync(CancellationToken cancellationToken) =>
        ContainsAsync("", Guid.Empty, cancellationToken);


    public async Task<bool> ContainsAsync(string consumer, Guid eventId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT EXISTS (SELECT FROM platform.processed_events WHERE consumer = @consumer AND event_id = @event)");
        command.Parameters.AddWithValue("consumer", consumer);
        command.Parameters.AddWithValue("event", eventId);
        try
        {
            return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        }
        catch (NpgsqlException exception)
        {
            throw new ProcessedEventsUnavailableException(exception);
        }
    }

    public async Task AddAsync(string consumer, Guid eventId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            INSERT INTO platform.processed_events (consumer, event_id) VALUES (@consumer, @event)
            ON CONFLICT DO NOTHING
            """);
        command.Parameters.AddWithValue("consumer", consumer);
        command.Parameters.AddWithValue("event", eventId);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (NpgsqlException exception)
        {
            throw new ProcessedEventsUnavailableException(exception);
        }
    }
}

/// <summary>A failure of the framework, not of a consumer.</summary>
internal sealed class ProcessedEventsUnavailableException(Exception inner)
    : Exception("Processed events cannot be looked up or recorded", inner);
