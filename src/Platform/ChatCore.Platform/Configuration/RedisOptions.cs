using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace ChatCore.Platform.Configuration;

/// <summary>Valkey or a compatible Redis, for all roles (ADR-0024).</summary>
public sealed class RedisOptions
{
    public const string Section = "Redis";
    public const string PasswordSecret = "redis_password";

    /// <summary>Host, port and client options; the password comes from the secret <see cref="PasswordSecret"/>.</summary>
    public string Configuration { get; set; } = "";
}

internal sealed class RedisOptionsValidator(ISecretSource secrets) : IValidateOptions<RedisOptions>
{
    public ValidateOptionsResult Validate(string? name, RedisOptions options)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Configuration))
        {
            errors.Add("Redis__Configuration is required.");
        }
        else if (TryParse(options.Configuration) is not { EndPoints.Count: > 0 } parsed)
        {
            errors.Add("Redis__Configuration must be host:port, optionally followed by valid client options.");
        }
        else if (!string.IsNullOrEmpty(parsed.Password))
        {
            errors.Add($"Redis__Configuration must not contain a password; use the secret {RedisOptions.PasswordSecret}.");
        }

        if (secrets.Find(RedisOptions.PasswordSecret) is null)
        {
            errors.Add($"The secret {RedisOptions.PasswordSecret} is missing or not readable.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static ConfigurationOptions? TryParse(string value)
    {
        try
        {
            return ConfigurationOptions.Parse(value);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return null;
        }
    }
}
