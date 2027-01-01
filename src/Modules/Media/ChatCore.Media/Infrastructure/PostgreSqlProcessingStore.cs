using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Media.Infrastructure;

internal sealed class PostgreSqlProcessingStore(NpgsqlDataSource dataSource, IOutboxWriter outbox) : IProcessingStore
{
    private static readonly EventType _ready = EventType.Parse(AttachmentReadyV1.EventType);
    private static readonly EventType _rejected = EventType.Parse(AttachmentRejectedV1.EventType);

    // The condition lets one of several workers win.
    private const string MarkReady = """
        UPDATE media.attachments
           SET status = 'ready', ready_at = now(), scan_status = @scan, processed_object_key = @key,
               thumbnail_object_key = @thumbnail, width = coalesce(@width, width), height = coalesce(@height, height),
               processed_size_bytes = @size
         WHERE id = @id AND status = 'uploaded'
        RETURNING workspace_id, conversation_id, message_seq
        """;

    private const string Reject = """
        UPDATE media.attachments
           SET status = 'rejected', reject_reason = @reason, scan_status = @scan
         WHERE id = @id AND status = 'uploaded'
        RETURNING workspace_id, conversation_id, message_seq
        """;

    public async Task<Attachment?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"{AttachmentRow.Select} WHERE id = @id");
        command.Parameters.AddWithValue("id", id);
        return await AttachmentRow.ReadAsync(command, cancellationToken);
    }

    public Task<bool> MarkReadyAsync(
        Guid id, ProcessedCopy? copy, string scanStatus, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            MarkReady,
            parameters =>
            {
                parameters.AddWithValue("scan", scanStatus);
                Add(parameters, "key", NpgsqlDbType.Text, copy?.Key);
                Add(parameters, "thumbnail", NpgsqlDbType.Text, copy?.ThumbnailKey);
                Add(parameters, "width", NpgsqlDbType.Integer, copy?.Width);
                Add(parameters, "height", NpgsqlDbType.Integer, copy?.Height);
                Add(parameters, "size", NpgsqlDbType.Bigint, copy?.SizeBytes);
            },
            (conversation, seq) => (_ready, new AttachmentReadyV1(id, conversation, seq)),
            cancellationToken);

    public async Task<int> CountTimeoutAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "UPDATE media.attachments SET processing_timeouts = processing_timeouts + 1 WHERE id = @id RETURNING processing_timeouts");
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(cancellationToken) is int count ? count : 0;
    }

    public Task<bool> RejectAsync(Guid id, string reason, string scanStatus, CancellationToken cancellationToken) =>
        ChangeAsync(
            id,
            Reject,
            parameters =>
            {
                parameters.AddWithValue("scan", scanStatus);
                parameters.AddWithValue("reason", reason);
            },
            (conversation, seq) => (_rejected, new AttachmentRejectedV1(id, reason, conversation, seq)),
            cancellationToken);

    private async Task<bool> ChangeAsync(
        Guid id,
        string sql,
        Action<NpgsqlParameterCollection> addParameters,
        Func<Guid?, long?, (EventType Type, object Data)> toEvent,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid workspace;
        (EventType Type, object Data) announced;
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        {
            command.Parameters.AddWithValue("id", id);
            addParameters(command.Parameters);
            await using var row = await command.ExecuteReaderAsync(cancellationToken);
            if (!await row.ReadAsync(cancellationToken))
            {
                return false;
            }

            workspace = row.GetGuid(0);
            announced = toEvent(ReadPlace(row).Conversation, ReadPlace(row).Seq);
        }

        await outbox.AddAsync(
            new OutboxEvent(announced.Type, id, workspace, announced.Data), transaction, cancellationToken);
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }

    private static (Guid? Conversation, long? Seq) ReadPlace(NpgsqlDataReader row) =>
        (row.IsDBNull(1) ? null : row.GetGuid(1), row.IsDBNull(2) ? null : row.GetInt64(2));

    private static void Add(NpgsqlParameterCollection parameters, string name, NpgsqlDbType type, object? value) =>
        parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
}
