using ChatCore.Migrator;
using Npgsql;
using static ChatCore.IntegrationTests.PostgreSqlFixture;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0007: the migration tool, on a real server, as the role app_migrator.</summary>
public sealed class MigrationTests(PostgreSqlFixture server) : IDisposable
{
    private const string Timeouts = "SET lock_timeout = '2s'; SET statement_timeout = '30s';\n";
    private readonly string _folder = Directory.CreateTempSubdirectory("migrations-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task All_migrations_run_and_a_second_run_changes_nothing()
    {
        var database = await server.CreateDatabaseAsync(Token);

        var first = await RunAsync(database, MigrationsFolder);
        var second = await RunAsync(database, MigrationsFolder);

        Assert.Equal(Directory.GetFiles(MigrationsFolder, "*.sql").Length, first.Count);
        Assert.Empty(second);
        Assert.Equal(1, await QueryAsync<int>(
            server.ConnectionString(database, "app_rw"), "SELECT data_epoch FROM platform.system_settings", Token));
    }

    [Fact]
    public async Task Scripts_run_in_the_order_of_their_numbers()
    {
        var database = await server.CreateDatabaseAsync(Token);
        Write("0002_second.sql", "ALTER TABLE demo.t ADD COLUMN y bigint;");
        Write("0001_first.sql", "CREATE SCHEMA demo; CREATE TABLE demo.t (x bigint);");

        Assert.Equal(["0001_first.sql", "0002_second.sql"], await RunAsync(database, _folder));
    }

    [Fact]
    public async Task Failing_script_leaves_nothing_behind_and_stops_the_run()
    {
        var database = await server.CreateDatabaseAsync(Token);
        Write("0001_first.sql", "CREATE SCHEMA demo;");
        Write("0002_broken.sql", "CREATE TABLE demo.half (x bigint); SELECT 1/0;");
        Write("0003_never.sql", "CREATE TABLE demo.never (x bigint);");

        var error = await Assert.ThrowsAsync<MigrationException>(() => RunAsync(database, _folder));

        Assert.Contains("0002_broken.sql", error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, await CountTablesAsync(database, "demo"));

        Write("0002_broken.sql", "CREATE TABLE demo.half (x bigint);");
        Assert.Equal(["0002_broken.sql", "0003_never.sql"], await RunAsync(database, _folder));
    }

    [Fact]
    public async Task Script_outside_a_transaction_can_create_an_index_concurrently()
    {
        var database = await server.CreateDatabaseAsync(Token);
        Write("0001_table.sql", "CREATE SCHEMA demo; CREATE TABLE demo.t (x bigint);");
        Write("0002_index.notx.sql", "CREATE INDEX CONCURRENTLY IF NOT EXISTS i ON demo.t (x);");

        await RunAsync(database, _folder);

        Assert.True(await QueryAsync<bool>(
            server.ConnectionString(database, "postgres"),
            "SELECT indisvalid FROM pg_index WHERE indexrelid = 'demo.i'::regclass",
            Token));
    }

    [Fact]
    public async Task Index_left_invalid_by_an_interrupted_build_is_reported_and_not_recorded_as_applied()
    {
        var database = await server.CreateDatabaseAsync(Token);
        Write("0001_table.sql", "CREATE SCHEMA demo; CREATE TABLE demo.t (x bigint); INSERT INTO demo.t VALUES (1), (1);");
        Write("0002_index.notx.sql", "CREATE UNIQUE INDEX CONCURRENTLY IF NOT EXISTS i ON demo.t (x);");
        await Assert.ThrowsAsync<MigrationException>(() => RunAsync(database, _folder)); // Fails halfway: duplicates.

        var retry = await Assert.ThrowsAsync<MigrationException>(() => RunAsync(database, _folder));

        Assert.Contains("demo.i", retry.Message, StringComparison.Ordinal);
        await ExecuteAsync(
            server.ConnectionString(database, "app_migrator"),
            "DROP INDEX demo.i; TRUNCATE demo.t",
            Token);
        Assert.Equal(["0002_index.notx.sql"], await RunAsync(database, _folder));
    }

    [Fact]
    public async Task Migration_gives_up_quickly_when_it_cannot_get_a_lock()
    {
        var database = await server.CreateDatabaseAsync(Token);
        Write("0001_table.sql", "CREATE SCHEMA demo; CREATE TABLE demo.t (x bigint);");
        await RunAsync(database, _folder);
        await using var busy = new NpgsqlConnection(server.ConnectionString(database, "postgres"));
        await busy.OpenAsync(Token);
        await using var transaction = await busy.BeginTransactionAsync(Token);
        await using var read = new NpgsqlCommand("SELECT count(*) FROM demo.t", busy, transaction);
        await read.ExecuteScalarAsync(Token);
        Write("0002_column.sql", "ALTER TABLE demo.t ADD COLUMN y bigint;");

        var error = await Assert.ThrowsAsync<MigrationException>(() => RunAsync(database, _folder));

        Assert.Equal(PostgresErrorCodes.LockNotAvailable, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [Fact]
    public async Task Two_runs_at_the_same_time_apply_each_script_once()
    {
        var database = await server.CreateDatabaseAsync(Token);
        Write("0001_slow.sql", "CREATE SCHEMA demo; CREATE TABLE demo.t (x bigint); SELECT pg_sleep(1);");

        var runs = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => Task.Run(() => RunAsync(database, _folder), Token)));

        Assert.Equal(["0001_slow.sql"], runs.SelectMany(run => run));
    }

    private Task<IReadOnlyList<string>> RunAsync(string database, string folder) =>
        MigrationRunner.RunAsync(server.ConnectionString(database, "app_migrator"), folder, Token);

    private Task<long> CountTablesAsync(string database, string schema) =>
        QueryAsync<long>(
            server.ConnectionString(database, "postgres"),
            $"SELECT count(*) FROM pg_tables WHERE schemaname = '{schema}'",
            Token);

    private void Write(string name, string sql) => File.WriteAllText(Path.Combine(_folder, name), Timeouts + sql);
}
