using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Events;
using ChatCore.Platform.Outbox;
using Npgsql;

namespace ChatCore.Media.Infrastructure;

internal sealed class PostgreSqlFileStore(NpgsqlDataSource dataSource) : IFileStore
{
    public async Task<IReadOnlyList<Attachment>> FindAsync(
        IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        await using var command = dataSource.CreateCommand($"{AttachmentRow.Select} WHERE id = ANY(@ids)");
        command.Parameters.AddWithValue("ids", ids.ToArray());
        return await AttachmentRow.ReadAllAsync(command, cancellationToken);
    }
}

internal sealed class PostgreSqlBindingStore(NpgsqlDataSource dataSource, IOutboxWriter outbox) : IBindingStore
{
    private static readonly EventType _ready = EventType.Parse(AttachmentReadyV1.EventType);
    private static readonly EventType _rejected = EventType.Parse(AttachmentRejectedV1.EventType);
    private static readonly EventType _unavailable = EventType.Parse(AttachmentUnavailableV1.EventType);

    private const string Bind = """
        UPDATE media.attachments SET bound_at = now(), conversation_id = @conversation, message_seq = @seq WHERE id = @id
        """;

    private const string BindAvatar = """
        UPDATE media.attachments SET bound_at = now()
         WHERE id = @current AND uploader_id = @owner AND purpose = 'avatar' AND bound_at IS NULL
        """;

    // The cleanup deletes them. Until then nobody else can read them, because they are not the current one.
    private const string ReleaseAvatars = """
        UPDATE media.attachments SET bound_at = NULL
         WHERE uploader_id = @owner AND purpose = 'avatar' AND bound_at IS NOT NULL AND id IS DISTINCT FROM @current
        """;

    // As in the index attachments_unbound_idx.
    private const string FindUnattached = $"""
        {AttachmentRow.Select}
         WHERE bound_at IS NULL AND status IN ('pending','uploaded','processing','ready') AND created_at < @before
         ORDER BY created_at LIMIT @count
        """;

    // The name of a file is personal data and is not needed any more.
    private const string Delete = """
        UPDATE media.attachments SET status = 'deleted', deleted_at = now(), original_name = ''
         WHERE id = ANY(@ids) AND bound_at IS NULL AND status <> 'deleted'
        """;

    public async Task BindAsync(
        Guid attachmentId,
        Guid workspaceId,
        Guid senderId,
        (Guid ConversationId, long Seq) place,
        string? knownStatus,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Attachment? file;
        // Locked, so that the end of the processing comes before or after this: either it sees the message, or this its result.
        await using (var find = new NpgsqlCommand($"{AttachmentRow.Select} WHERE id = @id FOR UPDATE", connection, transaction))
        {
            find.Parameters.AddWithValue("id", attachmentId);
            file = await AttachmentRow.ReadAsync(find, cancellationToken);
        }

        if (file?.Place == place)
        {
            return; // The same event again.
        }

        (EventType Type, object Data)? news;
        if (file is not { IsBound: false, Purpose: AttachmentPurpose.Message, Status: not AttachmentStatus.Deleted }
            || file.UploaderId != senderId)
        {
            news = (_unavailable, new AttachmentUnavailableV1(attachmentId, place.ConversationId, place.Seq));
        }
        else
        {
            await using var bind = new NpgsqlCommand(Bind, connection, transaction);
            bind.Parameters.AddWithValue("id", attachmentId);
            bind.Parameters.AddWithValue("conversation", place.ConversationId);
            bind.Parameters.AddWithValue("seq", place.Seq);
            await bind.ExecuteNonQueryAsync(cancellationToken);
            news = file.Status == knownStatus ? null : file.Status switch
            {
                AttachmentStatus.Ready => (_ready, new AttachmentReadyV1(attachmentId, place.ConversationId, place.Seq)),
                AttachmentStatus.Rejected =>
                    (_rejected, new AttachmentRejectedV1(attachmentId, file.RejectReason!, place.ConversationId, place.Seq)),
                _ => null, // Whoever processes it says it, and knows the message by then.
            };
        }

        if (news is var (type, data))
        {
            await outbox.AddAsync(new OutboxEvent(type, attachmentId, workspaceId, data), transaction, cancellationToken);
        }

        await transaction.CommitAsync(CancellationToken.None);
    }

    public async Task BindAvatarAsync(Guid ownerId, Guid? currentId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var sql in (string[])[BindAvatar, ReleaseAvatars])
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("owner", ownerId);
            command.Parameters.Add(new NpgsqlParameter("current", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)currentId ?? DBNull.Value });
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(CancellationToken.None);
    }

    public async Task<IReadOnlyList<Attachment>> FindUnattachedAsync(
        DateTimeOffset createdBefore, int count, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(FindUnattached);
        command.Parameters.AddWithValue("before", createdBefore.UtcDateTime);
        command.Parameters.AddWithValue("count", count);
        return await AttachmentRow.ReadAllAsync(command, cancellationToken);
    }

    public async Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Delete);
        command.Parameters.AddWithValue("ids", ids.ToArray());
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
