using System.Net;
using System.Text.Json;
using ChatCore.Identity.Application.Ports;
using ChatCore.Platform.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-003, BR-025, BR-026: signing in, and what somebody learns or breaks who has no password.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR003_SignIn(AccountSystem accounts)
{
    private const string WrongPassword = "this is the wrong password";

    // Nothing refills during a test.
    private static readonly (string, string)[] _strict =
    [
        ("RateLimits:SignInPerAccount:Permits", "3"), ("RateLimits:SignInPerAccount:Seconds", "86400"),
        ("RateLimits:SignInPerAccountDaily:Seconds", "86400"),
        ("RateLimits:SignInPerAccountFromAnywhere:Permits", "5"),
        ("RateLimits:SignInPerAccountFromAnywhere:Seconds", "86400"),
        ("Proxy:TrustedNetworks", "127.0.0.0/8,::1/128"),
    ];

    [Fact]
    public async Task Given_the_right_password_creates_a_session_for_the_device()
    {
        var email = await accounts.RegisterVerifiedAsync();

        // Another spelling of the address, as for the registration.
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email.ToUpperInvariant()));

        Assert.Equal(await accounts.UserIdAsync(email), session.UserId);
        Assert.Equal(300, session.Body.GetProperty("expires_in").GetInt32());
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken));
        Assert.Equal("Chrome on Windows|30|90", await accounts.QueryAsync<string>(
            $"""
            SELECT concat_ws('|', d.name, extract(day FROM idle_expires_at - s.created_at), extract(day FROM absolute_expires_at - s.created_at))
              FROM identity.sessions s JOIN identity.devices d ON d.id = device_id
             WHERE s.id = '{session.SessionId}' AND d.id = '{session.DeviceId}' AND s.user_id = '{session.UserId}'
            """));
        Assert.Equal($"user|{session.UserId}|session|{session.SessionId}", await accounts.QueryAsync<string>(
            $"SELECT concat_ws('|', actor_type, actor_id, target_type, target_id) FROM platform.audit_logs WHERE action = 'auth.login.succeeded' AND actor_id = '{session.UserId}'"));
    }

    [Fact]
    public async Task Refresh_token_is_only_in_a_cookie_with_the_attributes_of_ADR_0013()
    {
        var session = await accounts.SignInNewAsync();

        var attributes = session.SetCookie.Split("; ").Skip(1).Select(attribute => attribute.ToLowerInvariant()).Order();
        Assert.Equal(["httponly", "max-age=2592000", "path=/v1/auth", "samesite=strict", "secure"], attributes);
        Assert.Equal(86, session.Cookie.Length); // Two times 256 bits.
        Assert.DoesNotContain(session.Cookie, session.Body.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM identity.sessions s WHERE s::text LIKE '%{session.Cookie[..20]}%'"));
    }

    [Fact]
    public async Task Password_is_normalised_as_for_the_registration()
    {
        // The same letters: composed when registering, decomposed when signing in, as another keyboard sends them.
        var (email, token) = await accounts.RegisterNewAsync();
        const string Password = "mật khẩu của Ánh rất dài";
        using var completed = await accounts.CompleteAsync(token, Password.Normalize(global::System.Text.NormalizationForm.FormC));

        using var response = await accounts.SignInAsync(email, Password.Normalize(global::System.Text.NormalizationForm.FormD));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Given_any_reason_to_refuse_gives_the_same_answer_after_the_same_work()
    {
        // Time itself is too noisy for a test. What takes time is the password check and the statements.
        var hasher = new RecordingHasher(accounts.Api.Services.GetRequiredService<IPasswordHasher>());
        var api = accounts.Start("api", services => services.AddSingleton<IPasswordHasher>(hasher));
        var verified = await accounts.RegisterVerifiedAsync();
        var (unverified, _) = await accounts.RegisterNewAsync();
        var (earlier, _) = await accounts.RegisterNewAsync(); // Registered before STORY-0109, with a password.
        await accounts.System.ExecuteAsync(
            $"INSERT INTO identity.credentials (user_id, password_hash, password_changed_at) VALUES ('{await accounts.UserIdAsync(earlier)}', '{hasher.Hash(AccountSystem.Password)}', now())");
        var locked = await StatusAsync("locked");
        var closing = await StatusAsync("pending_deletion");
        using var warmUp = await accounts.SignInAsync(verified, WrongPassword, api: api);

        var cases = new (string Email, string Password, string? Reason)[]
        {
            (AccountSystem.NewEmail(), AccountSystem.Password, "unknown_account"),
            (verified, WrongPassword, "wrong_password"),
            (unverified, AccountSystem.Password, "account_unverified"),
            (earlier, AccountSystem.Password, "account_unverified"),
            (locked, WrongPassword, "wrong_password"),
            (locked, AccountSystem.Password, "account_locked"),
            (closing, AccountSystem.Password, "account_closed"),
        };
        var answers = new HashSet<string>();
        foreach (var (email, password, reason) in cases)
        {
            hasher.Checked.Clear();
            var trace = Cluster.NewId().ToString("N");
            var audits = await CountFailuresAsync(reason!);

            using var response = await accounts.SignInAsync(
                email, password, api: api, traceParent: $"00-{trace}-00f067aa0ba902b7-01");

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            var parameters = Assert.Single(hasher.Checked);
            answers.Add(string.Join('\n',
                await DescribeAsync(response),
                parameters,
                accounts.Logs.Statements.Count(traceId => traceId == trace)));
            Assert.Equal(audits + 1, await CountFailuresAsync(reason!));
        }

        Assert.Single(answers);
        Assert.Contains("$argon2id$v=19$m=19456,t=2,p=1$", answers.Single(), StringComparison.Ordinal);

        async Task<string> StatusAsync(string status)
        {
            var email = await accounts.RegisterVerifiedAsync();
            await accounts.System.ExecuteAsync(
                $"UPDATE identity.users SET status = '{status}' WHERE id = '{await accounts.UserIdAsync(email)}'");
            return email;
        }

        Task<long> CountFailuresAsync(string reason) => accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.login.failed' AND actor_id IS NULL AND metadata->>'reason' = '{reason}'");
    }

    [Fact]
    public async Task Given_too_many_failures_returns_429_with_Retry_After_whether_the_account_exists_or_not()
    {
        var api = accounts.Start("api", _strict);
        foreach (var email in new[] { await accounts.RegisterVerifiedAsync(), AccountSystem.NewEmail() })
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var failed = await FromAsync("198.51.100.1", email, WrongPassword, api);
                Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
            }

            using var limited = await FromAsync("198.51.100.1", email, AccountSystem.Password, api);

            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task Stranger_cannot_lock_the_owner_out()
    {
        var api = accounts.Start("api", _strict);
        var email = await accounts.RegisterVerifiedAsync();
        var owner = await TestSession.ReadAsync(await FromAsync("192.0.2.1", email, AccountSystem.Password, api));
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var guess = await FromAsync("198.51.100.2", email, WrongPassword, api);
        }

        // One stranger does not affect other addresses, so a new device gets in.
        using var newDevice = await FromAsync("192.0.2.2", email, AccountSystem.Password, api);
        Assert.Equal(HttpStatusCode.OK, newDevice.StatusCode);

        // Many addresses together use up the limit for unknown devices, but not that of a device of the owner.
        for (var address = 3; address < 6; address++)
        {
            using var guess = await FromAsync($"198.51.100.{address}", email, WrongPassword, api);
        }

        using var unknownDevice = await FromAsync("192.0.2.3", email, AccountSystem.Password, api);
        using var inventedDevice = await FromAsync("192.0.2.4", email, AccountSystem.Password, api, Cluster.NewId());
        var stranger = await accounts.SignInNewAsync();
        using var otherAccountsDevice = await FromAsync("192.0.2.6", email, AccountSystem.Password, api, stranger.DeviceId);
        using var knownDevice = await FromAsync("192.0.2.5", email, AccountSystem.Password, api, owner.DeviceId);
        Assert.Equal(HttpStatusCode.TooManyRequests, otherAccountsDevice.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, unknownDevice.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, inventedDevice.StatusCode);
        Assert.Equal(HttpStatusCode.OK, knownDevice.StatusCode);
    }

    [Fact]
    public async Task Successful_sign_ins_do_not_count_towards_the_limits()
    {
        var api = accounts.Start("api", [.. _strict, ("RateLimits:SignInPerAddress:Permits", "3"), ("RateLimits:SignInPerAddress:Seconds", "86400")]);
        var email = await accounts.RegisterVerifiedAsync();

        for (var attempt = 0; attempt < 8; attempt++)
        {
            using var response = await FromAsync("192.0.2.77", email, AccountSystem.Password, api);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task Given_too_many_failures_from_one_address_returns_429_for_every_account()
    {
        var api = accounts.Start("api", [.. _strict, ("RateLimits:SignInPerAddress:Permits", "2"), ("RateLimits:SignInPerAddress:Seconds", "86400")]);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var failed = await FromAsync("198.51.100.99", AccountSystem.NewEmail(), WrongPassword, api);
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using var limited = await FromAsync("198.51.100.99", AccountSystem.NewEmail(), WrongPassword, api);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }

    [Fact]
    public async Task Wait_grows_for_somebody_who_goes_on_guessing()
    {
        // FR-003. With the defaults: first the limit of 15 minutes, then the one of a day.
        var limiter = accounts.Api.Services.GetRequiredService<IRateLimiter>();
        var email = AccountSystem.NewEmail();
        var address = IPAddress.Parse("198.51.100.200");
        var quick = RateLimitKey.ForAccount(RateLimitScope.SignInPerAccount, email, address, knownDevice: null);
        var daily = RateLimitKey.ForAccount(RateLimitScope.SignInPerAccountDaily, email, address, knownDevice: null);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            Assert.True((await limiter.AcquireAsync([quick, daily], TestContext.Current.CancellationToken)).IsAllowed);
        }

        var first = await limiter.AcquireAsync([quick, daily], TestContext.Current.CancellationToken);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await limiter.AcquireAsync([daily], TestContext.Current.CancellationToken); // Later ones, after waiting.
        }

        var later = await limiter.AcquireAsync([quick, daily], TestContext.Current.CancellationToken);
        Assert.InRange(first.RetryAfter, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90));
        Assert.InRange(later.RetryAfter, TimeSpan.FromMinutes(40), TimeSpan.FromMinutes(48));
    }

    [Fact]
    public async Task Only_a_few_passwords_are_checked_at_the_same_time()
    {
        var hasher = new RecordingHasher(accounts.Api.Services.GetRequiredService<IPasswordHasher>());
        var api = accounts.Start(
            "api", services => services.AddSingleton<IPasswordHasher>(hasher), ("Auth:MaxConcurrentPasswordHashes", "2"));

        var responses = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ =>
            accounts.SignInAsync(AccountSystem.NewEmail(), WrongPassword, api: api)));

        Assert.Equal(2, hasher.MostAtOnce);
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
    }

    [Fact]
    public async Task Given_no_free_slot_in_time_returns_503_and_does_not_count_the_attempt()
    {
        using var hasher = new BlockingHasher(accounts.Api.Services.GetRequiredService<IPasswordHasher>());
        var api = accounts.Start(
            "api",
            services => services.AddSingleton<IPasswordHasher>(hasher),
            [.. _strict, ("RateLimits:SignInPerAccount:Permits", "1"), ("Auth:MaxConcurrentPasswordHashes", "1")]);
        var email = await accounts.RegisterVerifiedAsync();
        var first = Task.Run(() => accounts.SignInAsync(AccountSystem.NewEmail(), WrongPassword, api: api));
        await EventSystem.EventuallyAsync(() => Task.FromResult(hasher.IsBusy), "the only slot is taken");

        using var refused = await accounts.SignInAsync(email, api: api);
        hasher.Release();
        using var other = await first;
        using var later = await accounts.SignInAsync(email, api: api);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
    }

    [Fact]
    public async Task Failure_is_recorded_also_when_the_client_does_not_wait_for_the_answer()
    {
        using var hasher = new BlockingHasher(accounts.Api.Services.GetRequiredService<IPasswordHasher>());
        var api = accounts.Start("api", services => services.AddSingleton<IPasswordHasher>(hasher));
        var email = await accounts.RegisterVerifiedAsync();
        var user = await accounts.UserIdAsync(email);
        using var client = new CancellationTokenSource();
        using var content = global::System.Net.Http.Json.JsonContent.Create(
            new { email, password = WrongPassword, device = new { name = "x" } });
        var request = api.Client.PostAsync("/v1/auth/login", content, client.Token);
        await EventSystem.EventuallyAsync(() => Task.FromResult(hasher.IsBusy), "the password is being checked");

        await client.CancelAsync();
        await Task.WhenAny(request);
        await Task.Delay(500, TestContext.Current.CancellationToken); // Until the server has noticed.
        hasher.Release();

        await EventSystem.EventuallyAsync(
            async () => await accounts.QueryAsync<long>(
                $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.login.failed' AND target_id = '{user}'") == 1,
            "the failure is in the audit log");
    }

    [Theory]
    [InlineData("UPDATE identity.credentials SET password_hash = 'changed' WHERE user_id = '{0}'")]
    [InlineData("UPDATE identity.users SET status = 'locked' WHERE id = '{0}'")]
    public async Task Change_of_the_account_during_the_sign_in_counts(string change)
    {
        // Whoever changes the password or suspends the account locks the user first, and revokes the sessions. A sign-in
        // that waits for this lock must not create another one afterwards.
        var email = await accounts.RegisterVerifiedAsync();
        var user = await accounts.UserIdAsync(email);
        var token = TestContext.Current.CancellationToken;
        await using var connection = new Npgsql.NpgsqlConnection(accounts.System.AdminConnectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await ExecuteAsync($"SELECT 1 FROM identity.users WHERE id = '{user}' FOR UPDATE");

        var signIn = accounts.SignInAsync(email);
        await EventSystem.EventuallyAsync(
            async () => await accounts.QueryAsync<bool>(
                "SELECT EXISTS (SELECT FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database())"),
            "the sign-in waits for the lock");
        await ExecuteAsync(change.Replace("{0}", $"{user}", StringComparison.Ordinal));
        await transaction.CommitAsync(token);

        using var response = await signIn;
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await accounts.QueryAsync<long>($"SELECT count(*) FROM identity.sessions WHERE user_id = '{user}'"));

        async Task ExecuteAsync(string sql)
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(token);
        }
    }

    [Fact]
    public async Task Same_device_keeps_one_session()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var first = await TestSession.ReadAsync(await accounts.SignInAsync(email));

        var second = await TestSession.ReadAsync(await accounts.SignInAsync(email, device: first.DeviceId));

        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(first.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(second.AccessToken));
        Assert.Equal("limit_exceeded", await ReasonAsync(first));
    }

    [Fact]
    public async Task Device_of_somebody_else_is_not_taken_over()
    {
        var other = await accounts.SignInNewAsync();

        var session = await TestSession.ReadAsync(
            await accounts.SignInAsync(await accounts.RegisterVerifiedAsync(), device: other.DeviceId));

        Assert.NotEqual(other.DeviceId, session.DeviceId);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(other.AccessToken));
    }

    [Fact]
    public async Task Given_more_than_20_devices_ends_the_oldest_session_also_when_they_sign_in_at_once()
    {
        // Until its answer, an attempt counts towards the limit.
        var api = accounts.Start("api", ("RateLimits:SignInPerAccount:Permits", "100"));
        var email = await accounts.RegisterVerifiedAsync();
        var oldest = await TestSession.ReadAsync(await accounts.SignInAsync(email, api: api));

        var others = await Task.WhenAll(Enumerable.Range(0, 21).Select(async _ =>
            await TestSession.ReadAsync(await accounts.SignInAsync(email, api: api))));

        Assert.Equal(20, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM identity.sessions WHERE user_id = '{oldest.UserId}' AND revoked_at IS NULL"));
        Assert.Equal("limit_exceeded", await ReasonAsync(oldest));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(oldest.AccessToken));
        Assert.Equal(22, others.Append(oldest).Select(session => session.DeviceId).Distinct().Count());
    }

    [Theory]
    [InlineData("""{"password":"x","device":{"name":"x"}}""", "/email")]
    [InlineData("""{"email":"no-at-sign","password":"x","device":{"name":"x"}}""", "/email")]
    [InlineData("""{"email":"a@example.test","device":{"name":"x"}}""", "/password")]
    [InlineData("""{"email":"a@example.test","password":"x"}""", "/device")]
    [InlineData("""{"email":"a@example.test","password":"x","device":{}}""", "/device/name")]
    [InlineData("""{"email":"a@example.test","password":"x","device":{"name":"a\nb"}}""", "/device/name")]
    [InlineData("""{"email":"a@example.test","password":"x\ufffe","device":{"name":"x"}}""", "/password")]
    public async Task Given_an_invalid_field_names_it(string body, string field)
    {
        using var content = new StringContent(body, null, "application/json");
        using var response = await accounts.Api.Client.PostAsync(
            "/v1/auth/login", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    [Fact]
    public async Task Given_the_flag_is_off_nobody_can_sign_in_but_sessions_go_on()
    {
        var api = accounts.Start("api", ("Features:accounts.sign_in", "false"));
        var session = await accounts.SignInNewAsync();

        using var response = await accounts.SignInAsync(await accounts.RegisterVerifiedAsync(), api: api);
        using var refreshed = await accounts.PostSessionAsync("refresh", session.Cookie, api: api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
    }

    private Task<string?> ReasonAsync(TestSession session) =>
        accounts.QueryAsync<string>($"SELECT revoke_reason FROM identity.sessions WHERE id = '{session.SessionId}'");

    /// <summary>A sign-in from another client address, which only the trusted proxy may name.</summary>
    private static async Task<HttpResponseMessage> FromAsync(
        string address, string email, string password, RoleHost api, Guid? device = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/login");
        request.Headers.Add("X-Forwarded-For", address);
        request.Content = global::System.Net.Http.Json.JsonContent.Create(
            new { email, password, device = new { id = device, name = "x" } });
        return await api.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<string> DescribeAsync(HttpResponseMessage response)
    {
        var body = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        return JsonSerializer.Serialize(new
        {
            response.StatusCode,
            Headers = response.Headers.Concat(response.Content.Headers)
                .Where(header => header.Key is not ("Date" or "Content-Length")),
            Body = body.EnumerateObject().Where(field => field.Name != "trace_id").Select(field => $"{field}"),
        });
    }

    private sealed class RecordingHasher(IPasswordHasher inner) : IPasswordHasher
    {
        private int _running;
        private int _most;

        /// <summary>Algorithm and parameters of the hashes that passwords were compared with.</summary>
        public global::System.Collections.Concurrent.ConcurrentQueue<string> Checked { get; } = new();

        public int MostAtOnce => _most;

        public string Hash(string password) => inner.Hash(password);

        public bool Verify(string password, string hash)
        {
            var running = Interlocked.Increment(ref _running);
            InterlockedMax(running);
            Checked.Enqueue(hash[..(hash.LastIndexOf("p=1$", StringComparison.Ordinal) + 4)]);
            try
            {
                return inner.Verify(password, hash);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        private void InterlockedMax(int value)
        {
            for (var most = _most; value > most; most = _most)
            {
                Interlocked.CompareExchange(ref _most, value, most);
            }
        }
    }

    /// <summary>Holds every check until it is released.</summary>
    internal sealed class BlockingHasher(IPasswordHasher inner) : IPasswordHasher, IDisposable
    {
        private readonly ManualResetEventSlim _released = new();

        public bool IsBusy { get; private set; }

        public void Release() => _released.Set();

        public string Hash(string password) => inner.Hash(password);

        public bool Verify(string password, string hash)
        {
            IsBusy = true;
            _released.Wait(TimeSpan.FromSeconds(30));
            return inner.Verify(password, hash);
        }

        public void Dispose() => _released.Dispose();
    }
}
