using System.Globalization;
using System.Net;
using ChatCore.IntegrationTests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.Host.Tests;

/// <summary>Starts the real host with explicit settings. No setting points at a running service.</summary>
internal sealed class TestHost : WebApplicationFactory<Program>
{
    public const string PeerHeader = "X-Test-Peer";

    // Nothing listens on port 1, so connections fail immediately.
    private const string Unreachable = "127.0.0.1";
    private readonly Dictionary<string, string?> _settings;
    private readonly string _secrets = Directory.CreateTempSubdirectory("chatcore-secrets-").FullName;
    private readonly string _environment;

    public TestHost(string? role, string environment = "Demo", params (string Key, string? Value)[] overrides)
    {
        _environment = environment;
        _settings = new()
        {
            ["APP_ROLE"] = role,
            ["Secrets:Path"] = _secrets,
            ["Redis:Configuration"] = $"{Unreachable}:1,connectTimeout=200",
        };
        File.WriteAllText(Path.Combine(_secrets, "redis_password"), "test-only\n");
        if (role is "api" or "worker")
        {
            _settings["Database:ConnectionString"] = $"Host={Unreachable};Port=1;Username=app_rw;Database=chatcore;Timeout=1";
            File.WriteAllText(Path.Combine(_secrets, "db_app_password"), "test-only");
            File.WriteAllText(Path.Combine(_secrets, "cursor_hmac_key"), new string('t', 32));
        }

        if (role is "api")
        {
            WriteSecret("jwt_signing_keys", TestKey.SetOf(new TestKey("test-1")));
            _settings["Auth:Issuer"] = "chat-core-test";
            _settings["Auth:Audience"] = "chat-core-test";
            _settings["Public:AppUrl"] = "http://localhost";
            _settings["Public:RealtimeUrl"] = "ws://localhost/rt/v1";
            _settings["Public:FilesUrl"] = "http://files.localhost";
            _settings["ObjectStorage:Endpoint"] = "http://127.0.0.1:1";
            _settings["ObjectStorage:Region"] = "garage";
            WriteSecret("vapid_public_key", VapidKeys.Current.Public);
            WriteSecret("objectstore_api_access_key", "GK000000000000000000000000");
            WriteSecret("objectstore_api_secret_key", new string('0', 64));
        }

        if (role is "gateway")
        {
            _settings["Gateway:AllowedOrigins"] = "http://localhost";
        }

        if (role is "worker")
        {
            _settings["Email:SmtpHost"] = Unreachable;
            _settings["Email:From"] = "no-reply@chat-core.test";
            _settings["Public:AppUrl"] = "http://localhost";
            _settings["ObjectStorage:Endpoint"] = "http://127.0.0.1:1";
            _settings["ObjectStorage:Region"] = "garage";
            _settings["Push:VapidSubject"] = "mailto:admin@example.com";
            _settings["Push:AllowedHosts"] = "push.test";
            WriteSecret("vapid_public_key", VapidKeys.Current.Public);
            WriteSecret("vapid_private_key", VapidKeys.Current.Private);
            WriteSecret("objectstore_worker_access_key", "GK000000000000000000000000");
            WriteSecret("objectstore_worker_secret_key", new string('0', 64));
        }

        foreach (var (key, value) in overrides)
        {
            _settings[key] = value;
        }
    }

    /// <summary>For a test that starts the program as a process of its own, with the same settings.</summary>
    public void CopySettingsTo(IDictionary<string, string?> environment)
    {
        environment["DOTNET_ENVIRONMENT"] = _environment;
        foreach (var (key, value) in _settings)
        {
            environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;
        }
    }

    public void WriteSecret(string name, string value) => File.WriteAllText(Path.Combine(_secrets, name), value);

    public void DeleteSecret(string name) => File.Delete(Path.Combine(_secrets, name));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        foreach (var (key, value) in _settings.Where(setting => setting.Value is not null))
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, FailingEndpoints>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_secrets))
        {
            Directory.Delete(_secrets, recursive: true);
        }
    }

    /// <summary>Adds endpoints that fail in the ways the platform has to translate.</summary>
    private sealed class FailingEndpoints : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // The test server has no network, so the test names the other end of the connection.
            app.Use((HttpContext context, RequestDelegate nextRequest) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[PeerHeader], out var peer))
                {
                    context.Connection.RemoteIpAddress = peer;
                }

                return nextRequest(context);
            });
            next(app);
            app.Use(async (HttpContext context, RequestDelegate nextRequest) =>
            {
                switch (context.Request.Path.Value)
                {
                    case "/test/throw":
                        throw new InvalidOperationException("internal detail: table messaging.messages");
                    case "/test/bad-request":
                        throw new BadHttpRequestException("internal detail", StatusCodes.Status413PayloadTooLarge);
                    case "/test/address":
                        await context.Response.WriteAsync(context.Connection.RemoteIpAddress!.ToString());
                        break;
                    case "/test/problem":
                        // As a module fails: with a code of its own (FailureResults).
                        await TypedResults.Problem(
                            statusCode: int.Parse(context.Request.Query["status"]!, CultureInfo.InvariantCulture),
                            extensions: new Dictionary<string, object?> { ["code"] = "test.specific" }).ExecuteAsync(context);
                        break;
                    case "/test/validation":
                        await TypedResults.ValidationProblem(
                            new Dictionary<string, string[]> { ["/content/0/text"] = ["too long"] }).ExecuteAsync(context);
                        break;
                    default:
                        await nextRequest(context);
                        break;
                }
            });
        };
    }
}
