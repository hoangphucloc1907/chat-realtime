using Microsoft.Extensions.Options;
using Npgsql;

namespace ChatCore.Platform.Configuration;

/// <summary>PostgreSQL, for the api and worker roles only (ADR-0004).</summary>
public sealed class DatabaseOptions
{
    public const string Section = "Database";
    public const string PasswordSecret = "db_app_password";

    /// <summary>Without the password, which comes from the secret <see cref="PasswordSecret"/>.</summary>
    public string ConnectionString { get; set; } = "";
}

internal sealed class DatabaseOptionsValidator(ISecretSource secrets) : IValidateOptions<DatabaseOptions>
{
    public ValidateOptionsResult Validate(string? name, DatabaseOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            errors.Add("Database__ConnectionString is required.");
        }
        else if (!TryParse(options.ConnectionString, out var parsed))
        {
            // The parser's own message may repeat the value.
            errors.Add("Database__ConnectionString is not a valid connection string.");
        }
        else
        {
            if (string.IsNullOrEmpty(parsed.Host) || string.IsNullOrEmpty(parsed.Database)
                || string.IsNullOrEmpty(parsed.Username))
            {
                errors.Add("Database__ConnectionString must contain Host, Database and Username.");
            }

            if (!string.IsNullOrEmpty(parsed.Password))
            {
                errors.Add(
                    $"Database__ConnectionString must not contain a password; use the secret {DatabaseOptions.PasswordSecret}.");
            }
        }

        if (secrets.Find(DatabaseOptions.PasswordSecret) is null)
        {
            errors.Add($"The secret {DatabaseOptions.PasswordSecret} is missing or not readable.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static bool TryParse(string value, out NpgsqlConnectionStringBuilder parsed)
    {
        parsed = [];
        try
        {
            parsed.ConnectionString = value;
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
