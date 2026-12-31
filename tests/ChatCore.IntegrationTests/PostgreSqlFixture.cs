using ChatCore.IntegrationTests;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(PostgreSqlFixture))]

namespace ChatCore.IntegrationTests;

/// <summary>One PostgreSQL server for the whole run; every test class creates its own database.</summary>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    // The image of compose.yaml (ADR-0024).
    private const string Image =
        "postgres:18.7-trixie@sha256:5bf055c7e002b432aea71501b03b09c53097f68e4456a87529efb48637fae579";

    public const string Password = "test-only";
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithCommand("-c", "max_connections=400") // At most 284 were open at a time with 13 systems, nearly all of them idle.
        .Build();
    private readonly SemaphoreSlim _roles = new(1);
    private int _databases;

    public static string MigrationsFolder => Path.Combine(AppContext.BaseDirectory, "migrations");

    public async ValueTask InitializeAsync() => await _container.StartAsync();

    public async ValueTask DisposeAsync()
    {
        _roles.Dispose();
        await _container.DisposeAsync();
    }

    /// <summary>An empty database with the roles of data-model §2.5, prepared exactly as in Compose.</summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var name = $"test_{Interlocked.Increment(ref _databases)}";
        await ExecuteAsync(ConnectionString("postgres", "postgres"), $"CREATE DATABASE {name}", cancellationToken);

        var roles = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "postgres", "roles.sql"), cancellationToken);
        // Roles belong to the server, not to one database, so two test classes must not change them at the same time.
        await _roles.WaitAsync(cancellationToken);
        try
        {
            var result = await _container.ExecScriptAsync(
                $"\\connect {name}\n\\set app_password '{Password}'\n\\set migrator_password '{Password}'\n{roles}",
                cancellationToken);
            Assert.True(result.ExitCode == 0, result.Stderr);
        }
        finally
        {
            _roles.Release();
        }

        return name;
    }

    public string ConnectionString(string database, string role) =>
        new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            Database = database,
            Username = role,
            Password = role == "postgres" ? PostgreSqlBuilder.DefaultPassword : Password,
            Pooling = false,
        }.ConnectionString;

    public static async Task ExecuteAsync(string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<T?> QueryAsync<T>(
        string connectionString, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T?)await command.ExecuteScalarAsync(cancellationToken);
    }
}
