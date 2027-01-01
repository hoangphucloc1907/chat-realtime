using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ChatCore.IntegrationTests;
using ChatCore.Platform.Events;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
    [InlineData("worker", "Email:SmtpHost", "Email__SmtpHost")]
    [InlineData("worker", "Email:From", "Email__From")]
    [InlineData("worker", "Public:AppUrl", "Public__AppUrl")]
    [InlineData("api", "Public:AppUrl", "Public__AppUrl")]
    [InlineData("api", "Auth:Issuer", "Auth__Issuer")]
    [InlineData("api", "Auth:Audience", "Auth__Audience")]
    [InlineData("api", "Public:RealtimeUrl", "Public__RealtimeUrl")]
    [InlineData("api", "Public:FilesUrl", "Public__FilesUrl")]
    [InlineData("api", "ObjectStorage:Endpoint", "ObjectStorage__Endpoint")]
    [InlineData("api", "ObjectStorage:Region", "ObjectStorage__Region")]
    [InlineData("worker", "ObjectStorage:Endpoint", "ObjectStorage__Endpoint")]
    [InlineData("gateway", "Gateway:AllowedOrigins", "Gateway__AllowedOrigins")]
    public void Missing_setting_stops_startup_and_is_named(string role, string key, string expected)
    {
        using var host = new TestHost(role, overrides: (key, null));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("api", "db_app_password")]
    [InlineData("api", "cursor_hmac_key")]
    [InlineData("api", "jwt_signing_keys")]
    [InlineData("api", "vapid_public_key")]
    [InlineData("worker", "vapid_private_key")]
    [InlineData("worker", "vapid_public_key")]
    [InlineData("gateway", "redis_password")]
    [InlineData("worker", "objectstore_worker_secret_key")]
    public void Missing_secret_stops_startup_and_is_named(string role, string secret)
    {
        using var host = new TestHost(role);
        host.DeleteSecret(secret);

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains(secret, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("fcm.googleapis.com, https://evil.example")]
    [InlineData("*")]
    [InlineData("*.")]
    [InlineData("com")]
    [InlineData("*.com")]
    [InlineData("127.0.0.1")]
    [InlineData("fcm.googleapis.com:443")]
    public void List_of_push_services_that_says_more_than_names_stops_startup(string hosts)
    {
        using var host = new TestHost("api", overrides: ("Push:AllowedHosts", hosts));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("Push__AllowedHosts", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Push:VapidSubject", "")]
    [InlineData("Push:VapidSubject", "admin@example.com")]
    [InlineData("Push:VapidSubject", "mailto:nobody")]
    [InlineData("Push:VapidSubject", "http://example.com")]
    [InlineData("Push:VapidSubject", "mailto:\"a\"@example.com")]
    [InlineData("Push:CoalesceSeconds", "0")]
    [InlineData("Push:AllowedHosts", "*")]
    public void Worker_that_could_not_send_as_it_should_does_not_start(string key, string value)
    {
        using var host = new TestHost("worker", overrides: (key, value));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains(key.Replace(":", "__", StringComparison.Ordinal), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_keys_that_do_not_belong_together_stop_the_worker_and_are_not_in_the_error()
    {
        using var other = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var secret = Base64Url.EncodeToString(other.ExportParameters(includePrivateParameters: true).D);
        using var host = new TestHost("worker");
        host.WriteSecret("vapid_private_key", secret);

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("key pair", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Worker_needs_neither_keys_nor_contact_while_nothing_is_sent()
    {
        using var host = new TestHost(
            "worker", overrides: [("Features:notifications.push", "false"), ("Push:VapidSubject", null)]);
        host.DeleteSecret("vapid_private_key");

        using var client = host.CreateClient();
    }

    public static TheoryData<string, string> UnusableKeys => new()
    {
        { "not json", "not a JWK Set" },
        { "{}", "no key has the operation sign" },
        { KeySet((new TestKey("a"), false)), "no key has the operation sign" },
        { KeySet((new TestKey("a"), true), (new TestKey("b"), true)), "two keys have the operation sign" },
        { KeySet((new TestKey("a"), true), (new TestKey("a"), false)), "same kid" },
        { KeySet((new TestKey(""), true)), "needs a kid" },
        { KeySet((new TestKey("a"), true)).Replace("\"d\":\"", "\"d\":\"!", StringComparison.Ordinal), "not encoded as base64url" },
        { JsonSerializer.Serialize(new { keys = new[] { new TestKey("a").ToJwk(signs: true, isPrivate: false) } }), "not a JWK Set" },
        { """{"keys":[{"kty":"oct","kid":"a","k":"c2VjcmV0","key_ops":["sign","verify"]}]}""", "the type EC" },
    };

    [Theory]
    [MemberData(nameof(UnusableKeys))]
    public void Unusable_signing_keys_stop_startup_and_are_not_shown(string content, string reason)
    {
        using var host = new TestHost("api");
        host.WriteSecret("jwt_signing_keys", content);

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("jwt_signing_keys", error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"d\"", error.Message, StringComparison.Ordinal);
    }

    private static string KeySet(params (TestKey Key, bool Signs)[] keys) =>
        JsonSerializer.Serialize(new { keys = keys.Select(entry => entry.Key.ToJwk(entry.Signs)) });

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
    [InlineData("gateway", "Gateway:AllowedOrigins", "*", "Gateway__AllowedOrigins")]
    [InlineData("gateway", "Gateway:AllowedOrigins", "null", "Gateway__AllowedOrigins")]
    [InlineData("gateway", "Gateway:AllowedOrigins", "https://chat.example/", "Gateway__AllowedOrigins")]
    [InlineData("gateway", "Gateway:AllowedOrigins", "https://chat.example, chat.example", "Gateway__AllowedOrigins")]
    [InlineData("gateway", "Gateway:SendQueueFrames", "0", "SendQueueFrames")]
    [InlineData("gateway", "Gateway:HeartbeatSeconds", "30", "HeartbeatSeconds")] // BR-020 allows 30 s without a ping.
    [InlineData("gateway", "Gateway:SendQueueBytes", "65535", "SendQueueBytes")] // Less than the largest frame.
    [InlineData("api", "Public:RealtimeUrl", "https://chat.example/rt/v1", "Public__RealtimeUrl")]
    [InlineData("api", "Public:FilesUrl", "https://files.example/uploads", "Public__FilesUrl")]
    [InlineData("api", "Public:FilesUrl", "http://localhost:80", "Public__FilesUrl")] // The origin of the application.
    [InlineData("api", "ObjectStorage:Endpoint", "objectstore:9000", "ObjectStorage__Endpoint")]
    [InlineData("api", "Public:RealtimeUrl", "wss://chat.example/rt/v1?x=1", "Public__RealtimeUrl")]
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

    [Theory]
    [InlineData("api")]
    [InlineData("gateway")]
    public void Development_sign_in_is_refused_outside_Development(string role)
    {
        using var host = new TestHost(role, environment: "Demo", ("Auth:DevTokens", "true"));

        var error = Assert.Throws<OptionsValidationException>(() => host.CreateClient());

        Assert.Contains("Auth__DevTokens", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Development_token_is_worth_nothing_unless_it_is_switched_on()
    {
        using var host = new TestHost("api", environment: "Development");
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Authorization", $"Bearer dev.{Guid.AllBitsSet}.{Guid.AllBitsSet}");

        using var response = await client.PostAsync(
            $"/v1/conversations/{Guid.AllBitsSet}/messages", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void Gateway_starts_without_database_settings()
    {
        using var host = new TestHost("gateway");

        using var client = host.CreateClient();
    }

    [Fact]
    public void Worker_starts_with_every_feature_that_can_be_switched_off()
    {
        using var host = new TestHost(
            "worker", overrides: [("Features:messaging.fanout_repair", "false"), ("Features:messaging.receipts", "false")]);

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

    /// <summary>
    /// Only consumers trim the event streams (ADR-0032 §3), so a stream that none of them reads would grow for ever. Each
    /// needs at least one consumer without a feature flag.
    /// </summary>
    [Fact]
    public void Every_event_stream_has_a_consumer_also_with_every_feature_switched_off()
    {
        var settings = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build();
        var flags = settings.GetSection("Features").GetChildren().Select(flag => (flag.Path, (string?)"false")).ToArray();
        Assert.NotEmpty(flags);
        using var host = new TestHost("worker", overrides: flags);
        var published = typeof(Program).Assembly.GetReferencedAssemblies()
            .Where(name => name.Name!.StartsWith("ChatCore.", StringComparison.Ordinal))
            .SelectMany(name => Assembly.Load(name).GetReferencedAssemblies().Append(name))
            .Where(name => name.Name!.StartsWith("ChatCore.", StringComparison.Ordinal)
                && name.Name.EndsWith(".Contracts", StringComparison.Ordinal))
            .DistinctBy(name => name.FullName)
            .SelectMany(name => Assembly.Load(name).GetExportedTypes())
            .Select(type => type.GetField("EventType", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue())
            .OfType<string>()
            .Select(type => EventType.Parse(type).Stream)
            .ToHashSet();

        var consumed = host.Services.GetServices<IHostedService>().OfType<ValkeyConsumerGroup>()
            .SelectMany(consumer => consumer.Streams).ToHashSet();

        Assert.Superset(new HashSet<string> { "events:identity", "events:messaging", "events:media" }, published);
        Assert.Empty(published.Except(consumed));
    }

    [Theory]
    [InlineData("2027-01-01T00:00:00Z", "2027-01-02T00:00:01Z", "24 hours")]
    [InlineData("2027-01-02T00:00:00Z", "2027-01-01T00:00:00Z", "earlier")]
    public async Task Replay_that_is_refused_says_what_to_do_and_ends_with_an_error_code(
        string from, string until, string expected)
    {
        using var settings = new TestHost("worker");
        var start = new ProcessStartInfo(
            "dotnet", [typeof(Program).Assembly.Location, "replay-outbox", from, until])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        settings.CopySettingsTo(start.Environment);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await output;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, process.ExitCode);
        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.Contains("Nothing was changed", error, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", error, StringComparison.Ordinal);
    }
}
