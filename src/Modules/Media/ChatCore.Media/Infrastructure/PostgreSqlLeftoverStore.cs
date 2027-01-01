using ChatCore.Media.Application.Ports;
using Npgsql;

namespace ChatCore.Media.Infrastructure;

internal sealed class PostgreSqlLeftoverStore(NpgsqlDataSource dataSource) : ILeftoverStore
{
    // As in the index attachments_unused_upload_idx. A file that is no picture has no processed copy and stays.
    private const string FindUploads = """
        SELECT id, workspace_id, object_key FROM media.attachments
         WHERE original_deleted_at IS NULL AND (status IN ('rejected', 'deleted') OR processed_object_key IS NOT NULL)
         ORDER BY id LIMIT @count
           FOR UPDATE SKIP LOCKED
        """;

    // As in the index attachments_unused_copies_idx.
    private const string FindCopies = """
        SELECT id, workspace_id, object_key FROM media.attachments
         WHERE copies_deleted_at IS NULL AND status = 'deleted'
         ORDER BY id LIMIT @count
           FOR UPDATE SKIP LOCKED
        """;

    private const string MarkUploads = "UPDATE media.attachments SET original_deleted_at = now() WHERE id = ANY(@ids)";
    private const string MarkCopies = "UPDATE media.attachments SET copies_deleted_at = now() WHERE id = ANY(@ids)";

    private const string FindUnknown = """
        SELECT key FROM unnest(@keys) AS key
         WHERE NOT EXISTS (SELECT FROM media.attachments WHERE object_key = key AND original_deleted_at IS NULL)
        """;

    public async Task<IReadOnlyList<string>> FindUnknownAsync(
        IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(FindUnknown);
        command.Parameters.AddWithValue("keys", keys.ToArray());
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        var unknown = new List<string>();
        while (await rows.ReadAsync(cancellationToken))
        {
            unknown.Add(rows.GetString(0));
        }

        return unknown;
    }

    public async Task<int> DeleteAsync(
        LeftoverKind kind, int count, Func<Leftover, Task> delete, CancellationToken cancellationToken)
    {
        var (find, mark) = kind is LeftoverKind.Upload ? (FindUploads, MarkUploads) : (FindCopies, MarkCopies);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var found = new List<Leftover>();
        await using (var command = new NpgsqlCommand(find, connection, transaction))
        {
            command.Parameters.AddWithValue("count", count);
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
            {
                found.Add(new Leftover(rows.GetGuid(0), rows.GetGuid(1), rows.GetString(2)));
            }
        }

        if (found.Count == 0)
        {
            return 0;
        }

        // First from the storage: what is marked is never looked at again.
        await Task.WhenAll(found.Select(delete));
        await using (var command = new NpgsqlCommand(mark, connection, transaction))
        {
            command.Parameters.AddWithValue("ids", found.Select(leftover => leftover.Id).ToArray());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(CancellationToken.None);
        return found.Count;
    }
}
