using System.Data.Common;
using System.Text.Json;
using ChatCore.Platform.Results;
using Npgsql;
using NpgsqlTypes;

namespace ChatCore.Platform.Idempotency;

internal sealed class PostgreSqlIdempotencyKeys(NpgsqlDataSource dataSource) : IIdempotencyKeys
{
    // Released with the transaction, however it ends. Two keys with the same hash would only be told to try again.
    private const string Lock = "SELECT pg_try_advisory_xact_lock(hashtextextended('idempotency:' || @user || ':' || @key, 0))";

    private const string Find = """
        SELECT method_path = @method_path AND request_hash = @hash, status_code, response_body
          FROM platform.idempotency_keys
         WHERE user_id = @user AND key = @key AND expires_at > now()
        """;

    // An expired row may still be there until the cleanup job removes it.
    private const string Insert = """
        INSERT INTO platform.idempotency_keys
          (user_id, key, method_path, request_hash, status_code, response_body, expires_at)
        VALUES (@user, @key, @method_path, @hash, @status, @body, now() + interval '24 hours')
        ON CONFLICT (user_id, key) DO UPDATE
          SET method_path = excluded.method_path, request_hash = excluded.request_hash,
              status_code = excluded.status_code, response_body = excluded.response_body,
              created_at = now(), expires_at = excluded.expires_at
        """;

    public async Task<Result<StoredResponse?>> FindAsync(
        IdempotentRequest request, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        return await FindAsync(request, connection, cancellationToken);
    }

    public async Task<Result<StoredResponse?>> BeginAsync(
        IdempotentRequest request, DbTransaction transaction, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)transaction.Connection!;
        await using (var acquire = CreateCommand(Lock, request, connection))
        {
            if (await acquire.ExecuteScalarAsync(cancellationToken) is not true)
            {
                return new Failure(
                    FailureKind.Conflict, "request_in_progress", "The same request is being processed. Try again.");
            }
        }

        // Again, because another request may have finished since FindAsync. A statement of its own, so it sees what the
        // previous holder of the lock has committed.
        return await FindAsync(request, connection, cancellationToken);
    }

    public async Task CompleteAsync(
        IdempotentRequest request, StoredResponse response, DbTransaction transaction, CancellationToken cancellationToken)
    {
        await using var insert = CreateCommand(Insert, request, (NpgsqlConnection)transaction.Connection!);
        insert.Parameters.AddWithValue("status", response.StatusCode);
        insert.Parameters.AddWithValue("body", NpgsqlDbType.Jsonb, response.Body.GetRawText());
        await insert.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Result<StoredResponse?>> FindAsync(
        IdempotentRequest request, NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var find = CreateCommand(Find, request, connection);
        await using var reader = await find.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return (StoredResponse?)null;
        }

        if (!reader.GetBoolean(0))
        {
            return new Failure(
                FailureKind.RuleViolation,
                "idempotency_key_reused",
                "This Idempotency-Key was used for a different request.");
        }

        using var body = JsonDocument.Parse(reader.GetString(2));
        return new StoredResponse(reader.GetInt32(1), body.RootElement.Clone());
    }

    private static NpgsqlCommand CreateCommand(string sql, IdempotentRequest request, NpgsqlConnection connection)
    {
        var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("user", request.UserId);
        command.Parameters.AddWithValue("key", request.Key);
        if (sql is not Lock)
        {
            command.Parameters.AddWithValue("method_path", request.MethodPath);
            command.Parameters.AddWithValue("hash", NpgsqlDbType.Bytea, request.Hash);
        }

        return command;
    }
}
