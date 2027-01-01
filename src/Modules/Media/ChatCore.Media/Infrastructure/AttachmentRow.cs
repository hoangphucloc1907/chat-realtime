using ChatCore.Media.Domain;
using Npgsql;

namespace ChatCore.Media.Infrastructure;

internal static class AttachmentRow
{
    public const string Select = """
        SELECT id, workspace_id, uploader_id, purpose, status, original_name, declared_mime, detected_mime, size_bytes,
               object_key, reject_reason, width, height, thumbnail_object_key IS NOT NULL, scan_status,
               processed_size_bytes
          FROM media.attachments

        """;

    public static async Task<Attachment?> ReadAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var row = await command.ExecuteReaderAsync(cancellationToken);
        return await row.ReadAsync(cancellationToken) ? ToAttachment(row) : null;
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
        row.IsDBNull(10) ? null : row.GetString(10),
        row.IsDBNull(11) ? null : row.GetInt32(11),
        row.IsDBNull(12) ? null : row.GetInt32(12),
        row.GetBoolean(13),
        row.GetString(14),
        row.IsDBNull(15) ? null : row.GetInt64(15));
}
