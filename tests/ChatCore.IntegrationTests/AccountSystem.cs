using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ChatCore.IntegrationTests;

// Not in parallel with other tests: LogRecorder sees the spans of the whole process, which would slow them down.
// With the trait they get a process of their own in CI and in the Stop hook, beside all tests without it.
[CollectionDefinition(nameof(AccountTests), DisableParallelization = true)]
[Trait("Process", "accounts")]
public sealed class AccountTests : ICollectionFixture<AccountSystem>;

public sealed record Mail(string To, string From, string Subject, string Text);

/// <summary>An api and a worker with a real mail server (Mailpit) and a stand-in for the breached password service.</summary>
public sealed partial class AccountSystem(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    // The image of compose.yaml.
    private const string MailpitImage =
        "axllent/mailpit:v1.35.1@sha256:1f1a10999bb1ff72519f4d2693b1e08d878dd90f3beeb6abb5ecf1889f960721";

    public const string AppUrl = "http://app.test:18080";
    public const string Password = "correct horse battery staple";
    private readonly ValkeyServer _valkey = new();
    private readonly IContainer _mailpit = new ContainerBuilder(MailpitImage)
        .WithPortBinding(1025, assignRandomHostPort: true)
        .WithPortBinding(8025, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(
            request => request.ForPort(8025).ForPath("/readyz")))
        .Build();
    private HttpClient? _mailbox;

    /// <summary>Only for tests that look into it or stop it, and start it again.</summary>
    public ValkeyServer Valkey => _valkey;

    public TestSystem System { get; private set; } = null!;

    public BreachService Breaches { get; } = new();

    /// <summary>Everything api and worker log, before the allowlist removes anything.</summary>
    public LogRecorder Logs { get; } = new();

    public RoleHost Api { get; private set; } = null!;

    private (string, string)[] Settings =>
    [
        ("BreachedPasswords:BaseUrl", Breaches.Url),
        ("BreachedPasswords:TimeoutMilliseconds", "20000"),
        ("Email:SmtpHost", _mailpit.Hostname),
        ("Email:SmtpPort", $"{_mailpit.GetMappedPublicPort(1025)}"),
        ("Public:AppUrl", AppUrl + "/"),
        ("Gateway:AllowedOrigins", AppUrl),
        ("Events:RetryBaseMilliseconds", "10"),
    ];

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(
            _valkey.InitializeAsync().AsTask(), _mailpit.StartAsync(), Breaches.StartAsync());
        _mailbox = new HttpClient
        {
            BaseAddress = new Uri($"http://{_mailpit.Hostname}:{_mailpit.GetMappedPublicPort(8025)}"),
        };
        System = new TestSystem(postgreSql, _valkey);
        await System.InitializeAsync();
        Api = Start("api");
        Start("worker");
    }

    public async ValueTask DisposeAsync()
    {
        await System.DisposeAsync();
        Logs.Dispose();
        _mailbox?.Dispose();
        await Breaches.DisposeAsync();
        await _mailpit.DisposeAsync();
        await _valkey.DisposeAsync();
    }

    public RoleHost Start(string role, params (string, string)[] settings) => Start(role, null, settings);

    public RoleHost Start(string role, Action<IServiceCollection>? configure, params (string, string)[] settings) =>
        System.Start(
            role,
            services =>
            {
                services.AddSingleton<ILoggerProvider>(Logs);
                configure?.Invoke(services);
            },
            [.. Settings, .. settings]);

    public static string NewEmail() => $"Person.{Cluster.NewId():N}@Example.test";

    public static string NewUsername() => $"u_{Cluster.NewId():N}"[..32];

    public static object Registration(string email, string locale = "en") => new { email, locale };

    public Task<HttpResponseMessage> RegisterAsync(string email, string locale = "en") =>
        PostAsync("/v1/auth/register", Registration(email, locale));

    /// <summary>What the page behind the link of the e-mail sends (FR-002).</summary>
    public Task<HttpResponseMessage> CompleteAsync(
        string? token,
        string? password = Password,
        string? username = null,
        string? displayName = "Nguyễn Văn A",
        RoleHost? api = null) => PostAsync(
            "/v1/auth/verify-email",
            new { token, password, display_name = displayName, username = username ?? NewUsername() },
            api: api);

    /// <summary>Registers a new address and returns the token that its owner received.</summary>
    public async Task<(string Email, string Token)> RegisterNewAsync()
    {
        var email = NewEmail();
        using var response = await RegisterAsync(email);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (email, TokenIn(Assert.Single(await MailsAsync(email, 1))));
    }

    public async Task<string> RegisterVerifiedAsync()
    {
        var (email, token) = await RegisterNewAsync();
        using var response = await CompleteAsync(token);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return email;
    }

    public Task<HttpResponseMessage> ForgotAsync(string email, RoleHost? api = null) =>
        PostAsync("/v1/auth/password/forgot", new { email }, api: api);

    /// <summary>Asks for a reset and returns the token of the e-mail. Other e-mails may arrive at the same time.</summary>
    public async Task<string> RequestResetAsync(string email)
    {
        var before = await TokensAsync();
        using var response = await ForgotAsync(email);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        string? token = null;
        await EventSystem.EventuallyAsync(
            async () => (token = (await TokensAsync()).Except(before).SingleOrDefault()) is not null, "the link has arrived");
        return token!;

        async Task<string[]> TokensAsync() =>
        [
            .. from mail in await ReadMailsAsync(email)
               let link = Link().Match(mail.Text)
               where link.Groups["page"].Value == "reset-password"
               select link.Groups["token"].Value,
        ];
    }

    public Task<HttpResponseMessage> ResetAsync(
        string token, string password, object? device = null, RoleHost? api = null) => PostAsync(
            "/v1/auth/password/reset",
            device is null ? new { token, new_password = password } : new { token, new_password = password, device },
            api: api);

    public async Task<HttpResponseMessage> ChangeAsync(
        TestSession session, string? current, string? next, bool? revokeOthers = null, RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/password/change");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Content = JsonContent.Create(revokeOthers is null
            ? new { current_password = current, new_password = next }
            : (object)new { current_password = current, new_password = next, revoke_other_sessions = revokeOthers });
        return await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Neither its access token nor its cookie is worth anything, and the others have been told.</summary>
    public async Task AssertEndedAsync(TestSession session, string reason)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await UseAsync(session.AccessToken));
        using var refresh = await PostSessionAsync("refresh", session.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Equal(reason, await QueryAsync<string>(
            $"SELECT revoke_reason FROM identity.sessions WHERE id = '{session.SessionId}'"));
        Assert.Equal(1, await QueryAsync<long>(
            $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{session.SessionId}' AND type = 'chatcore.identity.session.revoked.v1'"));
    }

    /// <summary>
    /// Two requests at the same time in a known order: both wait at a row that the test has locked, and PostgreSQL gives it
    /// to them in the order of their arrival.
    /// </summary>
    public async Task<(HttpResponseMessage First, HttpResponseMessage Second)> InOrderAsync(
        string rowLock, Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(System.AdminConnectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = new NpgsqlCommand(rowLock, connection, transaction);
        await command.ExecuteNonQueryAsync(token);
        var one = first();
        await WaitingAsync(1);
        var two = second();
        await WaitingAsync(2);
        await transaction.CommitAsync(token);
        return (await one, await two);
    }

    public Task WaitingAsync(int count) => EventSystem.EventuallyAsync(
        async () => await QueryAsync<long>(
            "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()") == count,
        $"{count} requests wait for the row");

    /// <summary>One of the endpoints under /v1/me/sessions.</summary>
    public async Task<HttpResponseMessage> SessionListAsync(
        HttpMethod method, string? accessToken, string path = "", RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(method, "/v1/me/sessions" + path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Signs in with both.</summary>
    public async Task AssertPasswordAsync(string email, string right, string wrong)
    {
        using var refused = await SignInAsync(email, wrong);
        using var accepted = await SignInAsync(email, right);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        // All tests come from one address, and the failures of all of them together must not use its limit up.
        await ClearAddressLimitAsync("sign_in_per_address");
    }

    public async Task<HttpResponseMessage> PostAsync(
        string path, object? body, Guid? user = null, RoleHost? api = null, string? traceParent = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Content = body is null ? null : JsonContent.Create(body);
        if (user is { } id)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", new User(id, id).Token);
        }

        if (traceParent is not null)
        {
            request.Headers.Add("traceparent", traceParent);
        }

        return await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Signs in as the web client does.</summary>
    public async Task<HttpResponseMessage> SignInAsync(
        string email, string password = Password, Guid? device = null, RoleHost? api = null, string? traceParent = null) =>
        await PostAsync(
            "/v1/auth/login",
            new
            {
                email,
                password,
                device = device is null ? (object)new { name = "Chrome on Windows" } : new { id = device, name = "Chrome on Windows" },
            },
            api: api,
            traceParent: traceParent);

    /// <summary>A registered account that has signed in.</summary>
    public async Task<TestSession> SignInNewAsync(RoleHost? api = null) =>
        await TestSession.ReadAsync(await SignInAsync(await RegisterVerifiedAsync(), api: api));

    /// <summary>A request to refresh or logout; by default with the origin that a browser would send.</summary>
    public async Task<HttpResponseMessage> PostSessionAsync(
        string action,
        string? cookie,
        string? accessToken = null,
        string? origin = AppUrl,
        RoleHost? api = null,
        CancellationToken? cancellation = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/auth/{action}");
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"{TestSession.CookieName}={cookie}");
        }

        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await (api ?? Api).Client.SendAsync(request, cancellation ?? TestContext.Current.CancellationToken);
    }

    /// <summary>POST /v1/realtime/tickets</summary>
    public async Task<HttpResponseMessage> RequestTicketAsync(string? accessToken, RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/realtime/tickets");
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<string> TicketAsync(string accessToken, RoleHost? api = null)
    {
        using var response = await RequestTicketAsync(accessToken, api);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return body.GetProperty("ticket").GetString()!;
    }

    /// <summary>Opens the WebSocket as the web client does: ticket, handshake, hello.</summary>
    public async Task<RealtimeClient> ConnectAsync(RoleHost gateway, TestSession session) =>
        await RealtimeClient.ConnectAsync(gateway, await TicketAsync(session.AccessToken), AppUrl);

    /// <summary>The status of a request that needs a signed-in user.</summary>
    public async Task<HttpStatusCode> UseAsync(string accessToken, RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/sync/inbox");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    public Task<T?> QueryAsync<T>(string sql) =>
        PostgreSqlFixture.QueryAsync<T>(System.AdminConnectionString, sql, TestContext.Current.CancellationToken);

    public Task<Guid> UserIdAsync(string email) =>
        QueryAsync<Guid>($"SELECT id FROM identity.users WHERE lower(email::text) = lower('{email}')");

    public Task<string?> StatusAsync(string email) =>
        QueryAsync<string>($"SELECT status FROM identity.users WHERE lower(email::text) = lower('{email}')");

    /// <summary>Null when the account has no password.</summary>
    public Task<string?> PasswordHashAsync(string email) => QueryAsync<string>(
        $"SELECT password_hash FROM identity.credentials JOIN identity.users ON id = user_id WHERE lower(email::text) = lower('{email}')");

    /// <summary>Waits until the address has received this many messages; the newest comes first.</summary>
    public async Task<IReadOnlyList<Mail>> MailsAsync(string email, int count)
    {
        IReadOnlyList<Mail> mails = [];
        await EventSystem.EventuallyAsync(
            async () => (mails = await ReadMailsAsync(email)).Count >= count, $"{count} messages have arrived");
        Assert.Equal(count, mails.Count);
        return mails;
    }

    public async Task<IReadOnlyList<Mail>> ReadMailsAsync(string email)
    {
        var token = TestContext.Current.CancellationToken;
        var query = Uri.EscapeDataString($"to:\"{email}\"");
        var found = await _mailbox!.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={query}", token);
        var mails = new List<Mail>();
        foreach (var item in found.GetProperty("messages").EnumerateArray())
        {
            var mail = await _mailbox!.GetFromJsonAsync<JsonElement>(
                $"/api/v1/message/{item.GetProperty("ID").GetString()}", token);
            mails.Add(new Mail(
                mail.GetProperty("To")[0].GetProperty("Address").GetString()!,
                mail.GetProperty("From").GetProperty("Address").GetString()!,
                mail.GetProperty("Subject").GetString()!,
                mail.GetProperty("Text").GetString()!));
        }

        return mails;
    }

    /// <summary>All requests come from one address, so a test with a small limit starts with a full bucket.</summary>
    public Task ClearAddressLimitAsync(string limit = "register_per_address") => ClearLimitAsync(limit, "127.0.0.1");

    public async Task ClearLimitAsync(string limit, string id)
    {
        await using var valkey = await _valkey.ConnectAsync();
        await valkey.GetDatabase().KeyDeleteAsync($"rl:{limit}:{id}");
    }

    /// <summary>The events handled so far include every event in the outbox.</summary>
    public Task AllEventsHandledAsync() => EventSystem.EventuallyAsync(
        async () => await QueryAsync<long>(
            """
            SELECT count(*) FROM platform.outbox_events e
             WHERE type IN ('chatcore.identity.user.registered.v1', 'chatcore.identity.user.registration_repeated.v1',
                            'chatcore.identity.user.verification_requested.v1',
                            'chatcore.identity.user.password_reset_requested.v1',
                            'chatcore.identity.user.password_changed.v1')
               AND NOT EXISTS (SELECT FROM platform.processed_events p
                                WHERE p.event_id = e.id AND p.consumer = 'identity-mailer')
            """) == 0,
        "the mailer has handled every event");

    public static string TokenIn(Mail mail)
    {
        var link = Link().Match(mail.Text);
        Assert.True(link.Success, mail.Text);
        Assert.Equal("verify-email", link.Groups["page"].Value);
        return link.Groups["token"].Value;
    }

    [GeneratedRegex(@"^http://app\.test:18080/(?<page>verify-email|reset-password)#token=(?<token>[A-Za-z0-9_-]{43})\s*$", RegexOptions.Multiline)]
    private static partial Regex Link();
}

/// <summary>What a client has after signing in or refreshing.</summary>
public sealed record TestSession(string AccessToken, string Cookie, string SetCookie, JsonElement Body)
{
    public const string CookieName = "__Secure-chatcore_refresh";

    public Guid SessionId => Body.GetProperty("session_id").GetGuid();

    public Guid DeviceId => Body.GetProperty("device_id").GetGuid();

    public Guid UserId => Body.GetProperty("user").GetProperty("id").GetGuid();

    /// <param name="response">Disposed afterwards.</param>
    /// <param name="sent">The cookie of the request, which stays when the answer has none, as in a browser.</param>
    public static async Task<TestSession> ReadAsync(HttpResponseMessage response, string? sent = null)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            if (sent is not null && !response.Headers.Contains("Set-Cookie"))
            {
                return new TestSession(body.GetProperty("access_token").GetString()!, sent, "", body);
            }

            var header = Assert.Single(response.Headers.GetValues("Set-Cookie"));
            var pair = header.Split(';')[0].Split('=', 2);
            Assert.Equal(CookieName, pair[0]);
            return new TestSession(body.GetProperty("access_token").GetString()!, pair[1], header, body);
        }
    }
}

/// <summary>Answers like api.pwnedpasswords.com/range, with one breached password.</summary>
public sealed class BreachService : IAsyncDisposable
{
    public const string BreachedPassword = "password123456";
    private readonly WebApplication _app;

    public BreachService()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapGet("/range/{prefix}", (string prefix, HttpRequest request) =>
        {
            Requests.Enqueue(request.Path + " " + string.Join(' ', request.Headers.Select(header => $"{header}")));
            return Answer(prefix);
        });
    }

    public string Url { get; private set; } = "";

    public ConcurrentQueue<string> Requests { get; } = new();

    public Func<string, IResult> Answer { get; set; } = Normal;

    /// <summary>Contains <see cref="BreachedPassword"/>, and the other password as padding: with a count of 0.</summary>
    public static IResult Normal(string prefix) => Results.Text(string.Join("\r\n",
        new[] { (BreachedPassword, 42), (AccountSystem.Password, 0) }
            .Select(entry => (Hash: Hash(entry.Item1), Count: entry.Item2))
            .Where(entry => entry.Hash.StartsWith(prefix, StringComparison.Ordinal))
            .Select(entry => $"{entry.Hash[5..]}:{entry.Count}")
            .Prepend($"{new string('0', 35)}:3")));

#pragma warning disable CA5350 // The protocol of the service uses SHA-1.
    public static string Hash(string password) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350

    public async Task StartAsync()
    {
        await _app.StartAsync();
        Url = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

/// <summary>Keeps the text, the values and the exceptions of all log entries, and the tags of all spans.</summary>
public sealed class LogRecorder : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _entries = new();
    private readonly ActivityListener _spans;

    public LogRecorder()
    {
        _spans = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.DisplayName == "GET /range/{prefix}")
                {
                    return; // The stand-in for the breach service, which runs in this process.
                }

                // Npgsql has another kind of span, for a new connection of the pool.
                if (activity.Source.Name == "Npgsql" && activity.GetTagItem("db.query.text") is not null && !IsOfConsumer(activity))
                {
                    Statements.Enqueue(activity.TraceId.ToHexString());
                }

                _entries.Enqueue($"span {activity.Source.Name} {activity.DisplayName} "
                    + string.Join(' ', activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}"))
                    + string.Join(' ', activity.Events.SelectMany(item => item.Tags).Select(tag => $"{tag.Key}={tag.Value}")));
            },
        };
        ActivitySource.AddActivityListener(_spans);
    }

    public IReadOnlyCollection<string> Entries => _entries;

    /// <summary>The trace ID of every SQL statement of a request, without those of the worker, which continues its trace.</summary>
    public ConcurrentQueue<string> Statements { get; } = new();

    private static bool IsOfConsumer(Activity activity)
    {
        for (var parent = activity.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent.Kind is ActivityKind.Consumer)
            {
                return true;
            }
        }

        return false;
    }

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);

    public void Dispose() => _spans.Dispose();

    private sealed class Logger(string category, ConcurrentQueue<string> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            entries.Enqueue($"scope {category} {state}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(' ', pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                : "";
            entries.Enqueue($"{logLevel} {category} {formatter(state, exception)} {values} {exception}");
        }
    }
}
