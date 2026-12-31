using ChatCore.Media.Application.Ports;
using Npgsql;

namespace ChatCore.Media.Infrastructure;

internal sealed class PostgreSqlLeftoverStore(NpgsqlDataSource dataSource) : ILeftoverStore
{
    // As in the index attachments_leftover_idx. A file that is no picture has no processed copy and stays.
    private const string Find = """
        SELECT id, object_key FROM media.attachments
         WHERE original_deleted_at IS NULL AND (status = 'rejected' OR processed_object_key IS NOT NULL)
         ORDER BY id LIMIT @count
           FOR UPDATE SKIP LOCKED
        """;

    private const string Mark = "UPDATE media.attachments SET original_deleted_at = now() WHERE id = ANY(@ids)";

    public async Task<int> DeleteAsync(int count, Func<Leftover, Task> delete, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var found = new List<Leftover>();
        await using (var command = new NpgsqlCommand(Find, connection, transaction))
        {
            command.Parameters.AddWithValue("count", count);
            await using var rows = await command.ExecuteReaderAsync(cancellationToken);
            while (await rows.ReadAsync(cancellationToken))
            {
                found.Add(new Leftover(rows.GetGuid(0), rows.GetString(1)));
            }
        }

        if (found.Count == 0)
        {
            return 0;
        }

        // First from the storage: what is marked is never looked at again.
        await Task.WhenAll(found.Select(delete));
        await using (var command = new NpgsqlCommand(Mark, connection, transaction))
        {
            command.Parameters.AddWithValue("ids", found.Select(leftover => leftover.Id).ToArray());
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(CancellationToken.None);
        return found.Count;
    }
}
