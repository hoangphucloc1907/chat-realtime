using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Platform.Outbox;

internal sealed class PostgreSqlOutboxWriter(OutboxSignal signal, TimeProvider time) : IOutboxWriter
{
    private const string Insert = """
        INSERT INTO platform.outbox_events
          (id, aggregate_type, aggregate_id, workspace_id, type, stream, payload, traceparent)
        VALUES (@id, @aggregate_type, @aggregate_id, @workspace, @type, @stream, @payload, @traceparent)
        """;

    public async Task AddAsync(
        OutboxEvent outboxEvent, DbTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            Insert, (NpgsqlConnection)transaction.Connection!, (NpgsqlTransaction)transaction);
        command.Parameters.AddWithValue("id", UuidV7.Create(time));
        command.Parameters.AddWithValue("aggregate_type", outboxEvent.Type.Entity);
        command.Parameters.AddWithValue("aggregate_id", outboxEvent.AggregateId);
        command.Parameters.AddWithValue("workspace", outboxEvent.WorkspaceId);
        command.Parameters.AddWithValue("type", outboxEvent.Type.Name);
        command.Parameters.AddWithValue("stream", outboxEvent.Type.Stream);
        command.Parameters.AddWithValue(
            "payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(outboxEvent.Data, WireJson.Options));
        command.Parameters.AddWithValue(
            "traceparent", NpgsqlDbType.Text, (object?)Activity.Current?.Id ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
        signal.Raise();
    }
}
