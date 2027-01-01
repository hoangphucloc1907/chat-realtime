using System.Text.Json;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.Results;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Media.Infrastructure;

internal sealed class PostgreSqlAttachmentStore(
    NpgsqlDataSource dataSource, IIdempotencyKeys idempotency, IOutboxWriter outbox) : IAttachmentStore
{
    private static readonly EventType _uploaded = EventType.Parse(AttachmentUploadedV1.EventType);

    private const string Insert = """
        INSERT INTO media.attachments
          (id, workspace_id, uploader_id, purpose, status, original_name, declared_mime, size_bytes, object_key)
        VALUES (@id, @workspace, @uploader, @purpose, 'pending', @name, @mime, @size, @key)
        """;

    private const string Find = AttachmentRow.Select + """
         WHERE id = @id AND uploader_id = @uploader AND (@workspace IS NULL OR workspace_id = @workspace)
        """;

    // The condition lets one of several reports win.
    private const string Complete = """
        UPDATE media.attachments
           SET status = CASE WHEN @reason IS NULL THEN 'uploaded' ELSE 'rejected' END,
               uploaded_at = CASE WHEN @reason IS NULL THEN now() END,
               reject_reason = @reason, detected_mime = @mime, object_key = @key, width = @width, height = @height
         WHERE id = @id AND status = 'pending'
        """;

    public async Task<Result<Attachment>> CreateAsync(
        Attachment attachment, IdempotentRequest? request, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (request is not null)
        {
            var earlier = await idempotency.BeginAsync(request, transaction, cancellationToken);
            if (!earlier.IsSuccess)
            {
                return earlier.Failure;
            }

            if (earlier.Value is { } response)
            {
                await transaction.RollbackAsync(cancellationToken);
                return (await FindAsync(IdIn(response), request.UserId, workspaceId: null, cancellationToken))!;
            }
        }

        await using (var command = new NpgsqlCommand(Insert, connection, transaction))
        {
            command.Parameters.AddWithValue("id", attachment.Id);
            command.Parameters.AddWithValue("workspace", attachment.WorkspaceId);
            command.Parameters.AddWithValue("uploader", attachment.UploaderId);
            command.Parameters.AddWithValue("purpose", attachment.Purpose);
            command.Parameters.AddWithValue("name", attachment.Name);
            command.Parameters.AddWithValue("mime", attachment.DeclaredMime);
            command.Parameters.AddWithValue("size", attachment.SizeBytes);
            command.Parameters.AddWithValue("key", attachment.ObjectKey);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        if (request is not null)
        {
            // Only the ID: the form in the answer is a secret for ten minutes, and a repeated request needs a new one.
            await idempotency.CompleteAsync(
                request, new StoredResponse(201, JsonSerializer.SerializeToElement(attachment.Id)), transaction, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return attachment;
    }

    public async Task<Result<Attachment?>> FindEarlierAsync(IdempotentRequest request, CancellationToken cancellationToken)
    {
        var earlier = await idempotency.FindAsync(request, cancellationToken);
        return !earlier.IsSuccess && earlier.Failure is { } failure ? failure
            : earlier.Value is { } response
                ? await FindAsync(IdIn(response), request.UserId, workspaceId: null, cancellationToken)
                : (Attachment?)null;
    }

    public Task<Attachment?> FindAsync(
        Guid id, Guid uploaderId, Guid workspaceId, CancellationToken cancellationToken) =>
        FindAsync(id, uploaderId, (Guid?)workspaceId, cancellationToken);

    public async Task<bool> CompleteAsync(
        Attachment attachment, CheckedFile file, CancellationToken cancellationToken)
    {
        var (objectKey, detectedMime, rejectReason, size) = file;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var command = new NpgsqlCommand(Complete, connection, transaction))
        {
            command.Parameters.AddWithValue("id", attachment.Id);
            command.Parameters.AddWithValue("key", objectKey);
            AddNullable(command, "mime", NpgsqlDbType.Text, detectedMime);
            AddNullable(command, "reason", NpgsqlDbType.Text, rejectReason);
            AddNullable(command, "width", NpgsqlDbType.Integer, size?.Width);
            AddNullable(command, "height", NpgsqlDbType.Integer, size?.Height);
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                return false;
            }
        }

        if (rejectReason is null)
        {
            await outbox.AddAsync(
                new OutboxEvent(
                    _uploaded,
                    attachment.Id,
                    attachment.WorkspaceId,
                    new AttachmentUploadedV1(
                        attachment.Id, attachment.UploaderId, attachment.Purpose, detectedMime!, attachment.SizeBytes)),
                transaction,
                cancellationToken);
        }

        // Not the token of the request: the caller deletes the copy when this fails, which must not be a stored one (CG-31).
        await transaction.CommitAsync(CancellationToken.None);
        return true;
    }

    private static Guid IdIn(StoredResponse response) => response.Body.GetGuid();

    private async Task<Attachment?> FindAsync(
        Guid id, Guid uploaderId, Guid? workspaceId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Find);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("uploader", uploaderId);
        AddNullable(command, "workspace", NpgsqlDbType.Uuid, workspaceId);
        return await AttachmentRow.ReadAsync(command, cancellationToken);
    }

    private static void AddNullable(NpgsqlCommand command, string name, NpgsqlDbType type, object? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
}
