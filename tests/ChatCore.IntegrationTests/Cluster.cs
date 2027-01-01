using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatCore.Migrator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>One api and two gateways, each the real host on its own port, with their own database.</summary>
public sealed class Cluster(PostgreSqlFixture postgreSql, ValkeyFixture valkey) : TestSystem(postgreSql, valkey);

/// <summary>The hosts of one test or test class on a given Valkey server.</summary>
public class TestSystem(PostgreSqlFixture postgreSql, ValkeyServer valkey) : IAsyncLifetime
{
    public static readonly Guid WorkspaceId = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private readonly string _secrets = Directory.CreateTempSubdirectory("chatcore-secrets-").FullName;
    private readonly List<RoleHost> _hosts = [];
    private readonly SemaphoreSlim _storing = new(1);
    private int _people;
    private string _database = "";
    private RoleHost? _gateway1;
    private RoleHost? _gateway2;

    public RoleHost Api { get; private set; } = null!;

    /// <summary>Signs the access tokens of every api, unless a test writes another set.</summary>
    public TestKey SigningKey { get; } = new("test-1");

    // Started on first use: many tests need no gateway.
    public RoleHost Gateway1 => _gateway1 ??= Start("gateway");

    public RoleHost Gateway2 => _gateway2 ??= Start("gateway");

    public string AdminConnectionString => postgreSql.ConnectionString(_database, "postgres");

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_secrets, "db_app_password"), PostgreSqlFixture.Password);
        await File.WriteAllTextAsync(Path.Combine(_secrets, "redis_password"), ValkeyFixture.Password);
        await File.WriteAllTextAsync(Path.Combine(_secrets, "cursor_hmac_key"), new string('t', 32));
        await WriteSecretAsync("jwt_signing_keys", TestKey.SetOf(SigningKey));
        await WriteSecretAsync("objectstore_api_access_key", ObjectStorageFixture.Api.AccessKey);
        await WriteSecretAsync("objectstore_api_secret_key", ObjectStorageFixture.Api.SecretKey);
        await WriteSecretAsync("objectstore_worker_access_key", ObjectStorageFixture.Worker.AccessKey);
        await WriteSecretAsync("objectstore_worker_secret_key", ObjectStorageFixture.Worker.SecretKey);
        await WriteSecretAsync("vapid_public_key", VapidKeys.Current.Public);
        await WriteSecretAsync("vapid_private_key", VapidKeys.Current.Private);
        _database = await postgreSql.CreateDatabaseAsync(CancellationToken.None);
        await MigrationRunner.RunAsync(
            postgreSql.ConnectionString(_database, "app_migrator"),
            PostgreSqlFixture.MigrationsFolder,
            CancellationToken.None);
        Api = Start("api");
    }

    public const string TokenIssuer = "chat-core-test";
    public const string TokenAudience = "chat-core-test-clients";

    /// <summary>For hosts that start afterwards.</summary>
    public Task WriteSecretAsync(string name, string value) => File.WriteAllTextAsync(Path.Combine(_secrets, name), value);

    /// <summary>The setting of the application's database with a pool of another size.</summary>
    public (string Key, string Value) ConnectionStringWithPool(int size) =>
        ("Database:ConnectionString", new NpgsqlConnectionStringBuilder(postgreSql.ConnectionString(_database, "app_rw"))
        {
            Password = null,
            Pooling = true,
            MaxPoolSize = size,
        }.ConnectionString);

    public RoleHost Start(string role, params (string Key, string Value)[] settings) => Start(role, null, settings);

    public RoleHost Start(
        string role, Action<IServiceCollection>? configure, params (string Key, string Value)[] settings)
    {
        var application = new NpgsqlConnectionStringBuilder(postgreSql.ConnectionString(_database, "app_rw"))
        {
            Password = null,
            Pooling = true,
            MaxPoolSize = 15, // Several test classes share one server.
            // And its connections: by default a pool keeps those it does not need for 5 minutes.
            ConnectionIdleLifetime = 5,
            ConnectionPruningInterval = 1,
        };
        var host = new RoleHost(
        [
            ("APP_ROLE", role),
            ("Secrets:Path", _secrets),
            ("Database:ConnectionString", application.ConnectionString),
            ("Redis:Configuration", valkey.Address),
            ("Auth:DevTokens", "true"),
            ("Auth:Issuer", TokenIssuer),
            ("Auth:Audience", TokenAudience),
            // Out of the way of the tests that are not about them.
            ("RateLimits:SendPerUser:Permits", "1000000"),
            ("RateLimits:SendPerConversation:Permits", "1000000"),
            ("RateLimits:RegisterPerAddress:Permits", "1000000"),
            ("RateLimits:SignInPerAddress:Permits", "1000000"),
            ("RateLimits:ForgotPasswordPerAddress:Permits", "1000000"),
            // Nothing listens there; the tests that send e-mails or register name their own servers.
            ("Email:SmtpHost", "127.0.0.1"),
            ("Email:SmtpPort", "1"),
            ("Email:SmtpSecurity", "None"),
            ("Email:From", "chat-core <no-reply@chat-core.test>"),
            ("Public:AppUrl", "http://localhost"),
            ("Public:RealtimeUrl", "ws://localhost/rt/v1"),
            // Nothing listens there; the tests with files name their own storage.
            ("Public:FilesUrl", "http://files.localhost"),
            ("ObjectStorage:Endpoint", "http://127.0.0.1:1"),
            ("ObjectStorage:Region", "garage"),
            ("Gateway:AllowedOrigins", "http://localhost"),
            ("BreachedPasswords:BaseUrl", "http://127.0.0.1:1"),
            ("Push:VapidSubject", PushServices.Contact),
            // Never a real push service, whatever addresses a test stores.
            .. role == "worker" ? [("Push:AllowedHosts", PushServices.Host)] : Array.Empty<(string, string)>(),
            .. settings,
        ],
        configure,
        StorePeopleAsync);
        _hosts.Add(host);
        return host;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in Enumerable.Reverse(_hosts))
        {
            await host.DisposeAsync();
        }

        _storing.Dispose();
        Directory.Delete(_secrets, recursive: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Creates a conversation directly in the database; the endpoints for it come with EP-02.</summary>
    public async Task<Guid> CreateConversationAsync(params Guid[] members)
    {
        var id = Guid.CreateVersion7(TimeProvider.System.GetUtcNow());
        await using var connection = new NpgsqlConnection(AdminConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO messaging.conversations (id, workspace_id, kind, created_by, member_count)
            VALUES (@id, @workspace, 'group', @members[1], cardinality(@members));
            INSERT INTO messaging.conversation_members (conversation_id, user_id, workspace_id, joined_at_seq)
            SELECT @id, member, @workspace, 0 FROM unnest(@members) AS member;
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("workspace", WorkspaceId);
        command.Parameters.AddWithValue("members", members);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>
    /// Stores the accounts of everybody created since the last call. Requests do this by themselves; a test needs it only
    /// before it changes an account in the database.
    /// </summary>
    public async Task StorePeopleAsync()
    {
        await _storing.WaitAsync(TestContext.Current.CancellationToken);
        try
        {
            var people = People.After(_people);
            if (people.Length > 0)
            {
                await People.StoreAsync(AdminConnectionString, people);
                _people += people.Length;
            }
        }
        finally
        {
            _storing.Release();
        }
    }

    /// <summary>As the stories that suspend and delete accounts will do it (STORY-0905, STORY-1002).</summary>
    public async Task SetStatusAsync(User person, string status)
    {
        await StorePeopleAsync();
        await ExecuteAsync($"UPDATE identity.users SET status = '{status}' WHERE id = '{person.Id}'");
    }

    public Task MoveToAnotherWorkspaceAsync(User person) => ExecuteAsync($"""
        INSERT INTO identity.workspaces (id, slug, name) VALUES ('{person.DeviceId}', '{person.DeviceId}', 'Other');
        UPDATE identity.users SET workspace_id = '{person.DeviceId}' WHERE id = '{person.Id}'
        """);

    public Task ExecuteAsync(string sql) =>
        PostgreSqlFixture.ExecuteAsync(AdminConnectionString, sql, TestContext.Current.CancellationToken);

    public async Task<long> LastSeqAsync(Guid conversation) =>
        await PostgreSqlFixture.QueryAsync<long>(
            AdminConnectionString,
            $"SELECT last_seq FROM messaging.conversations WHERE id = '{conversation}'",
            TestContext.Current.CancellationToken);

    public Task<HttpResponseMessage> SendAsync(User sender, Guid conversation, string text, Guid? clientMsgId = null) =>
        SendBodyAsync(sender, conversation, new
        {
            client_msg_id = clientMsgId ?? NewId(),
            type = "text",
            content = new[] { new { type = "text", text } },
        });

    public async Task<HttpResponseMessage> SendBodyAsync(User? sender, Guid conversation, object body)
    {
        var response = await SendContentAsync(sender, conversation, JsonContent.Create(body));
        if (response.IsSuccessStatusCode)
        {
            Contract.Current.CheckRequest("MessageDraft", body);
        }

        return response;
    }

    public static HttpContent TextBody(string text, Guid? clientMsgId = null) => JsonContent.Create(new
    {
        client_msg_id = clientMsgId ?? NewId(),
        type = "text",
        content = new[] { new { type = "text", text } },
    });

    public async Task<HttpResponseMessage> SendContentAsync(
        User? sender, Guid conversation, HttpContent content, RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/conversations/{conversation}/messages");
        request.Content = content;
        if (sender is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", sender.Token);
        }

        return await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<HttpResponseMessage> GetAsync(User? reader, string path, RoleHost? api = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (reader is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", reader.Token);
        }

        return await (api ?? Api).Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static Guid NewId() => Guid.CreateVersion7(TimeProvider.System.GetUtcNow());
}

/// <summary>A person on one device, with an account and the token of the development sign-in.</summary>
public sealed record User(Guid Id, Guid DeviceId)
{
    public static User Create()
    {
        var user = new User(Cluster.NewId(), Cluster.NewId());
        People.Add(user.Id);
        return user;
    }

    /// <summary>The username of the account until the person changes it.</summary>
    public string Username => $"{Id:N}";

    public string Token => $"dev.{Id}.{DeviceId}";

    public User OnAnotherDevice() => this with { DeviceId = Cluster.NewId() };
}

public sealed class RoleHost : WebApplicationFactory<Program>
{
    private readonly (string Key, string Value)[] _settings;
    private readonly Action<IServiceCollection>? _configure;
    private readonly Lazy<HttpClient> _client;

    public RoleHost((string Key, string Value)[] settings, Action<IServiceCollection>? configure, Func<Task> storePeople)
    {
        _settings = settings;
        _configure = configure;
        UseKestrel(0);
        StartServer();
        _client = new Lazy<HttpClient>(() => CreateDefaultClient(new PeopleHandler(storePeople), new ContractHandler()));
    }

    public HttpClient Client => _client.Value;

    public Uri RealtimeUrl => new UriBuilder(Client.BaseAddress!) { Scheme = "ws", Path = "/rt/v1" }.Uri;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        if (_configure is not null)
        {
            builder.ConfigureServices(_configure);
        }
    }
}
