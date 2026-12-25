using System.Diagnostics;
using Microsoft.Extensions.Options;

namespace ChatCore.Host.Tests;

/// <summary>STORY-0008: missing mandatory configuration stops the process at startup (CG-07).</summary>
public sealed class ConfigurationTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("scheduler")]
    [InlineData("1")]
    public void Unknown_or_missing_role_stops_startup(string? role)
    {
        using var host = new TestHost(role);

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("APP_ROLE", error.Message, StringComparison.Ordinal);
        Assert.Contains("api, gateway, worker", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("api", "Database:ConnectionString", "Database__ConnectionString")]
    [InlineData("worker", "Database:ConnectionString", "Database__ConnectionString")]
    [InlineData("gateway", "Redis:Configuration", "Redis__Configuration")]
    [InlineData("api", "Redis:Configuration", "Redis__Configuration")]
    public void Missing_setting_stops_startup_and_is_named(string role, string key, string expected)
    {
        using var host = new TestHost(role, overrides: (key, null));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("api", "db_app_password")]
    [InlineData("gateway", "redis_password")]
    public void Missing_secret_stops_startup_and_is_named(string role, string secret)
    {
        using var host = new TestHost(role);
        host.DeleteSecret(secret);

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains(secret, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    [InlineData("abc")]
    [InlineData("")]
    public void Sample_ratio_outside_its_range_stops_startup(string ratio)
    {
        using var host = new TestHost("gateway", overrides: ("Otel:TraceSampleRatio", ratio));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("Otel__TraceSampleRatio", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("api", "Database:ConnectionString", "Database=chatcore;Username=app_rw", "Database__ConnectionString")]
    [InlineData("api", "Database:ConnectionString", "Host=db;Database=chatcore", "Database__ConnectionString")]
    [InlineData("api", "Database:ConnectionString", "nonsense", "Database__ConnectionString")]
    [InlineData("gateway", "Redis:Configuration", "valkey:6379,conectTimeout=200", "Redis__Configuration")]
    [InlineData("gateway", "Redis:Configuration", "connectTimeout=200", "Redis__Configuration")]
    public void Malformed_setting_stops_startup_and_is_named(string role, string key, string value, string expected)
    {
        using var host = new TestHost(role, overrides: (key, value));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Password_in_the_connection_string_is_refused_because_it_belongs_in_a_secret_file()
    {
        using var host = new TestHost(
            "api", overrides: ("Database:ConnectionString", "Host=127.0.0.1;Port=1;Password=leaked"));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("db_app_password", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("leaked", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Gateway_starts_without_database_settings()
    {
        using var host = new TestHost("gateway");

        using var client = host.CreateClient();
    }

    [Fact]
    public async Task Process_ends_with_an_error_code_and_names_every_missing_setting()
    {
        var start = new ProcessStartInfo("dotnet", [typeof(Program).Assembly.Location])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        start.Environment["APP_ROLE"] = "api";
        using var process = Process.Start(start)!;

        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await output;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, process.ExitCode);
        Assert.Contains("Redis__Configuration is required.", error, StringComparison.Ordinal);
        Assert.Contains("Database__ConnectionString is required.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", error, StringComparison.Ordinal);
    }
}
