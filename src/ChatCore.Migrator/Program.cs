using ChatCore.Platform.Configuration;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace ChatCore.Migrator;

internal static class Program
{
    private const string PasswordSecret = "db_migrator_password";

    private static async Task<int> Main()
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration["Database:ConnectionString"];
        var password = SecretSources.FromConfiguration(configuration).Find(PasswordSecret);
        if (string.IsNullOrWhiteSpace(connectionString) || password is null)
        {
            await Console.Error.WriteLineAsync($"Database__ConnectionString and the secret {PasswordSecret} are required.");
            return 1;
        }

        var folder = configuration["Migrations:Path"] ?? Path.Combine(AppContext.BaseDirectory, "migrations");
        try
        {
            var applied = await MigrationRunner.RunAsync(
                new NpgsqlConnectionStringBuilder(connectionString) { Password = password }.ConnectionString,
                folder,
                CancellationToken.None);
            Console.WriteLine(applied.Count == 0 ? "The database is up to date." : $"Applied: {string.Join(", ", applied)}");
            return 0;
        }
        catch (Exception exception) when (exception is MigrationException or NpgsqlException)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            return 1;
        }
    }
}
