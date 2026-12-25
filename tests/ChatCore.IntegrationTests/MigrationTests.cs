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
    public async Task Database_with_accounts_of_the_earlier_registration_keeps_them()
    {
        // STORY-0109: until 0004 the registration stored the password and the display name before the verification.
        var database = await server.CreateDatabaseAsync(Token);
        foreach (var file in Directory.GetFiles(MigrationsFolder, "*.sql")
            .Where(file => string.CompareOrdinal(Path.GetFileName(file), "0005") < 0))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }

        await RunAsync(database, _folder);
        var app = server.ConnectionString(database, "app_rw");
        const string Register = """
            WITH account AS (
              INSERT INTO identity.users (id, workspace_id, status, email, display_name, locale)
              SELECT gen_random_uuid(), id, '{0}', '{0}@example.test', 'Old', 'en' FROM identity.workspaces RETURNING id)
            INSERT INTO identity.credentials (user_id, password_hash, password_changed_at) SELECT id, 'old', now() FROM account
            """;
        await ExecuteAsync(app, Register.Replace("{0}", "unverified", StringComparison.Ordinal), Token);
        await ExecuteAsync(app, Register.Replace("{0}", "active", StringComparison.Ordinal), Token);

        await RunAsync(database, MigrationsFolder);

        Assert.Equal(2L, await QueryAsync<long>(
            app,
            "SELECT count(*) FROM identity.users JOIN identity.credentials ON user_id = id WHERE display_name = 'Old' AND password_hash = 'old'",
            Token));
        // The new registration has no name; the previous release, which may still run, cannot activate such an account.
        await ExecuteAsync(
            app,
            "INSERT INTO identity.users (id, workspace_id, status, email) SELECT gen_random_uuid(), id, 'unverified', 'new@example.test' FROM identity.workspaces",
            Token);
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            app, "UPDATE identity.users SET status = 'active' WHERE status = 'unverified' AND display_name IS NULL", Token));
        Assert.Equal("users_named_ck", error.ConstraintName);
    }

    [Fact]
    public async Task People_who_left_before_STORY_0203_get_the_name_and_picture_of_the_group()
    {
        // Until then nothing could change them, so the current ones are those of the removal.
        var database = await server.CreateDatabaseAsync(Token);
        foreach (var file in Directory.GetFiles(MigrationsFolder, "*.sql")
            .Where(file => string.CompareOrdinal(Path.GetFileName(file), "0010") < 0))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }

        await RunAsync(database, _folder);
        var app = server.ConnectionString(database, "app_rw");
        // More than one batch, one person who is still a member, and a conversation without a name.
        await ExecuteAsync(app, """
            INSERT INTO messaging.conversations (id, workspace_id, kind, title, avatar_attachment_id, created_by)
            VALUES ('00000000-0000-7000-8000-0000000000a1', gen_random_uuid(), 'group', 'then',
                    '00000000-0000-7000-8000-0000000000b1', gen_random_uuid()),
                   ('00000000-0000-7000-8000-0000000000a2', gen_random_uuid(), 'group', NULL, NULL, gen_random_uuid());
            INSERT INTO messaging.conversation_members (conversation_id, user_id, workspace_id, joined_at_seq, left_at_seq)
            SELECT '00000000-0000-7000-8000-0000000000a1'::uuid, gen_random_uuid(), gen_random_uuid(), 0, nullif(n, 0)
              FROM generate_series(0, 6000) AS n
             UNION ALL
            SELECT '00000000-0000-7000-8000-0000000000a2'::uuid, gen_random_uuid(), gen_random_uuid(), 0, 1
            """, Token);
        const string Recorded = """
            SELECT string_agg(concat_ws(' ', coalesce(left_title, '-'), left_avatar_attachment_id, n), '; ' ORDER BY n)
              FROM (SELECT left_title, left_avatar_attachment_id, count(*) AS n FROM messaging.conversation_members
                     GROUP BY left_title, left_avatar_attachment_id) AS groups
            """;

        await RunAsync(database, MigrationsFolder);

        const string Expected = "- 2; then 00000000-0000-7000-8000-0000000000b1 6000";
        Assert.Equal(Expected, await QueryAsync<string>(app, Recorded, Token));

        // Stopped halfway, it can be repeated, and what is recorded stays.
        await ExecuteAsync(app, "UPDATE messaging.conversations SET title = 'later' WHERE title IS NOT NULL", Token);
        await ExecuteAsync(
            server.ConnectionString(database, "app_migrator"),
            "DELETE FROM platform.schema_migrations WHERE scriptname LIKE '%_former_members_backfill.notx.sql'",
            Token);
        Assert.Single(await RunAsync(database, MigrationsFolder));
        Assert.Equal(Expected, await QueryAsync<string>(app, Recorded, Token));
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
