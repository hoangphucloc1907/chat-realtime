using DbUp;
using DbUp.Builder;
using DbUp.Engine;
using DbUp.Engine.Output;
using Npgsql;

namespace ChatCore.Migrator;

public sealed class MigrationException(string message, Exception? inner) : Exception(message, inner);

/// <summary>
/// Applies the pending scripts of a folder in the order of their numbers, with DbUp. Applied scripts are recorded in
/// platform.schema_migrations.
/// </summary>
public static class MigrationRunner
{
    /// <summary>
    /// Suffix of a script that runs outside a transaction, which CREATE INDEX CONCURRENTLY requires. Such a script may
    /// stop halfway, so it must be safe to repeat (checked by scripts/check-migrations.mjs).
    /// </summary>
    private const string WithoutTransaction = ".notx.sql";

    private const string JournalSchema = "platform";
    private const string JournalTable = "schema_migrations";

    // Any constant works, as long as nothing else in this database uses it.
    private const long LockId = 7_265_001;

    /// <summary>Returns the names of the scripts this run applied.</summary>
    /// <exception cref="MigrationException">A script failed; the scripts after it did not run.</exception>
    public static async Task<IReadOnlyList<string>> RunAsync(
        string connectionString, string folder, CancellationToken cancellationToken)
    {
        // Scripts change session settings, so a connection is never reused.
        connectionString = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;

        var scripts = new List<SqlScript>();
        foreach (var file in Directory.GetFiles(folder, "*.sql").Order(StringComparer.Ordinal))
        {
            scripts.Add(new SqlScript(Path.GetFileName(file), await File.ReadAllTextAsync(file, cancellationToken)));
        }

        // Two deploys at the same time: the second waits and then finds nothing to do. Closing the connection releases
        // the lock, also when this process dies.
        await using var guard = new NpgsqlConnection(connectionString);
        await guard.OpenAsync(cancellationToken);
        await ExecuteAsync(guard, $"SELECT pg_advisory_lock({LockId})", cancellationToken);
        await ExecuteAsync(guard, $"CREATE SCHEMA IF NOT EXISTS {JournalSchema}", cancellationToken);

        var pending = Configure(connectionString, scripts).Build().GetScriptsToExecute();
        var applied = new List<string>();
        foreach (var script in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (script.Name.EndsWith(WithoutTransaction, StringComparison.Ordinal))
            {
                await ThrowIfAnIndexIsInvalidAsync(guard, script.Name, cancellationToken);
            }

            // One engine per script, because DbUp has one transaction mode per engine. Inside a transaction, the script
            // and its journal row are committed together.
            var engine = Configure(connectionString, [script]);
            engine = script.Name.EndsWith(WithoutTransaction, StringComparison.Ordinal)
                ? engine.WithoutTransaction()
                : engine.WithTransactionPerScript();
            var result = engine.Build().PerformUpgrade();
            if (!result.Successful)
            {
                throw new MigrationException($"Migration {script.Name} failed: {result.Error.Message}", result.Error);
            }

            applied.Add(script.Name);
        }

        return applied;
    }

    /// <summary>
    /// An interrupted CREATE INDEX CONCURRENTLY leaves an index that queries ignore. IF NOT EXISTS would skip it on the
    /// next run, and the script would count as applied.
    /// </summary>
    private static async Task ThrowIfAnIndexIsInvalidAsync(
        NpgsqlConnection connection, string script, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT string_agg(indexrelid::regclass::text, ', ') FROM pg_index WHERE NOT indisvalid", connection);
        if (await command.ExecuteScalarAsync(cancellationToken) is string indexes)
        {
            throw new MigrationException(
                $"Migration {script} did not run: an interrupted build left invalid indexes ({indexes}). "
                + "Drop them with DROP INDEX CONCURRENTLY, then run the migrations again.",
                inner: null);
        }
    }

    private static UpgradeEngineBuilder Configure(string connectionString, IEnumerable<SqlScript> scripts) =>
        DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScripts(scripts)
            .JournalToPostgresqlTable(JournalSchema, JournalTable)
            .WithVariablesDisabled()
            // Each script sets its own statement_timeout.
            .WithExecutionTimeout(TimeSpan.Zero)
            .LogTo(new NoOpUpgradeLog());

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
