using ChatCore.Media.Domain;
using Npgsql;

namespace ChatCore.Media.Infrastructure;

internal static class AttachmentRow
{
    public const string Select = """
        SELECT id, workspace_id, uploader_id, purpose, status, original_name, declared_mime, detected_mime, size_bytes,
               object_key, reject_reason, width, height, scan_status, processed_size_bytes, processed_object_key,
               thumbnail_object_key, created_at, bound_at IS NOT NULL, conversation_id, message_seq
          FROM media.attachments

        """;

    public static async Task<Attachment?> ReadAsync(NpgsqlCommand command, CancellationToken cancellationToken) =>
        await ReadAllAsync(command, cancellationToken) is [var first, ..] ? first : null;

    public static async Task<IReadOnlyList<Attachment>> ReadAllAsync(
        NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        var found = new List<Attachment>();
        while (await row.ReadAsync(cancellationToken))
        {
            found.Add(ToAttachment(row));
        }

        return found;
    }

    private static Attachment ToAttachment(NpgsqlDataReader row) => new(
        row.GetGuid(0),
        row.GetGuid(1),
        row.GetGuid(2),
        row.GetString(3),
        row.GetString(4),
        row.GetString(5),
        row.GetString(6),
        row.IsDBNull(7) ? null : row.GetString(7),
        row.GetInt64(8),
        row.GetString(9),
        row.IsDBNull(10) ? null : row.GetString(10))
    {
        Width = row.IsDBNull(11) ? null : row.GetInt32(11),
        Height = row.IsDBNull(12) ? null : row.GetInt32(12),
        ScanStatus = row.GetString(13),
        ProcessedSizeBytes = row.IsDBNull(14) ? null : row.GetInt64(14),
        ProcessedKey = row.IsDBNull(15) ? null : row.GetString(15),
        ThumbnailKey = row.IsDBNull(16) ? null : row.GetString(16),
        CreatedAt = new DateTimeOffset(row.GetDateTime(17)),
        IsBound = row.GetBoolean(18),
        Place = row.IsDBNull(19) ? null : (row.GetGuid(19), row.GetInt64(20)),
    };
}
