using ChatCore.Migrator;
using Npgsql;
using static ChatCore.IntegrationTests.PostgreSqlFixture;

namespace ChatCore.IntegrationTests;

/// <summary>Least privilege of the database roles (data-model §2.5).</summary>
public sealed class DatabaseRoleTests(PostgreSqlFixture server)
{
    private const string InsertAudit = """
        INSERT INTO platform.audit_logs (id, workspace_id, actor_type, action)
        VALUES (gen_random_uuid(), gen_random_uuid(), 'system', 'test')
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("app_rw", InsertAudit, true)]
    [InlineData("app_rw", "SELECT count(*) FROM platform.audit_logs", true)]
    [InlineData("app_rw", "UPDATE platform.audit_logs SET action = 'x'", false)]
    [InlineData("app_rw", "DELETE FROM platform.audit_logs", false)]
    [InlineData("app_rw", "TRUNCATE platform.audit_logs", false)]
    [InlineData("app_rw", "DELETE FROM platform.outbox_events", true)]
    [InlineData("app_rw", "UPDATE platform.system_settings SET data_epoch = 2", false)]
    [InlineData("app_rw", "CREATE TABLE platform.t (x int)", false)]
    [InlineData("app_rw", "CREATE TABLE public.t (x int)", false)]
    [InlineData("app_rw", "CREATE SCHEMA mine", false)]
    [InlineData("app_rw", "DELETE FROM platform.schema_migrations", false)]
    [InlineData("app_maintenance", "DELETE FROM platform.audit_logs WHERE occurred_at < now()", true)]
    [InlineData("app_maintenance", "DELETE FROM platform.outbox_events WHERE published_at < now()", true)]
    [InlineData("app_maintenance", "UPDATE platform.audit_logs SET action = 'x'", false)]
    [InlineData("app_maintenance", InsertAudit, false)]
    [InlineData("app_maintenance", "DELETE FROM platform.idempotency_keys", false)]
    [InlineData("app_readonly", "SELECT count(*) FROM platform.audit_logs", true)]
    [InlineData("app_readonly", InsertAudit, false)]
    [InlineData("app_readonly", "SELECT count(*) FROM identity.users", true)]
    [InlineData("app_readonly", "SELECT count(*) FROM identity.credentials", false)]
    [InlineData("app_rw", "UPDATE identity.sessions SET revoked_at = now()", true)]
    [InlineData("app_rw", "DELETE FROM identity.sessions", false)]
    [InlineData("app_readonly", "UPDATE identity.sessions SET revoked_at = NULL", false)]
    [InlineData("app_rw", "INSERT INTO identity.workspaces (id, slug, name) VALUES (gen_random_uuid(), 'x', 'x')", false)]
    [InlineData("app_readonly", "DELETE FROM platform.outbox_events", false)]
    [InlineData("app_readonly", "SELECT analytics.weekly_active_conversations()", true)]
    [InlineData("app_rw", "SELECT analytics.weekly_active_conversations()", false)]
    [InlineData("app_rw", "DELETE FROM analytics.conversation_senders", false)]
    public async Task Role_can_do_only_what_it_needs(string role, string sql, bool allowed)
    {
        var database = await MigratedDatabaseAsync();
        // Roles without a login are entered from the superuser, as an operator would.
        await using var connection = new NpgsqlConnection(server.ConnectionString(database, "postgres"));
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand($"SET ROLE {role}; {sql}", connection);

        if (allowed)
        {
            await command.ExecuteNonQueryAsync(Token);
            return;
        }

        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Theory]
    [InlineData("app_rw", true)]
    [InlineData("app_migrator", true)]
    [InlineData("app_maintenance", false)]
    [InlineData("app_readonly", false)]
    public async Task No_application_role_is_privileged_and_only_two_can_sign_in(string role, bool login)
    {
        var database = await MigratedDatabaseAsync();

        var flags = await QueryAsync<string>(
            server.ConnectionString(database, "postgres"),
            $"SELECT concat_ws(',', rolcanlogin, rolsuper, rolcreaterole, rolcreatedb, rolbypassrls) FROM pg_roles WHERE rolname = '{role}'",
            Token);

        Assert.Equal($"{(login ? "t" : "f")},f,f,f,f", flags);
    }

    private async Task<string> MigratedDatabaseAsync()
    {
        var database = await server.CreateDatabaseAsync(Token);
        await MigrationRunner.RunAsync(server.ConnectionString(database, "app_migrator"), MigrationsFolder, Token);
        return database;
    }
}
