using System.Net;
using System.Security.Cryptography;
using System.Text;
using ChatCore.Identity.Application;
using ChatCore.Identity.Application.Ports;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>
/// FR-002, FR-006, SEC-041: whoever opens the link sets password, display name and username; the link works once and for 24
/// hours, and stays valid when the answer is an error.
/// </summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR002_VerifyEmail(AccountSystem accounts)
{
    private const string OtherPassword = "another good password";

    [Fact]
    public async Task Given_a_valid_link_activates_the_account_with_password_and_names()
    {
        var (email, token) = await accounts.RegisterNewAsync();
        var username = AccountSystem.NewUsername();

        using var response = await accounts.CompleteAsync(token, username: username, displayName: "Ngọc Ánh 👋");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var id = await accounts.UserIdAsync(email);
        Assert.Equal($"active|Ngọc Ánh 👋|{username}|true", await accounts.QueryAsync<string>(
            $"SELECT concat_ws('|', status, display_name, username, (email_verified_at IS NOT NULL)::text) FROM identity.users WHERE id = '{id}'"));
        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", await accounts.PasswordHashAsync(email), StringComparison.Ordinal);
        Assert.True(await HasPasswordAsync(email, AccountSystem.Password));
        Assert.Equal(1, await CountVerifiedEventsAsync(id));
    }

    [Fact]
    public async Task Given_somebody_else_registered_the_email_its_owner_still_sets_the_password()
    {
        var email = AccountSystem.NewEmail();
        using var attack = await accounts.PostAsync(
            "/v1/auth/register", new { email, locale = "en", password = OtherPassword, display_name = "Somebody else" });
        var token = AccountSystem.TokenIn(Assert.Single(await accounts.MailsAsync(email, 1)));

        using var response = await accounts.CompleteAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(await HasPasswordAsync(email, AccountSystem.Password));
        Assert.False(await HasPasswordAsync(email, OtherPassword));
    }

    [Fact]
    public async Task Given_an_account_of_the_earlier_registration_replaces_the_password_that_was_stored_then()
    {
        var (email, token) = await accounts.RegisterNewAsync();
        var id = await accounts.UserIdAsync(email);
        var stored = Hasher.Hash(OtherPassword);
        await accounts.System.ExecuteAsync(
            $"""
            UPDATE identity.users SET display_name = 'Somebody else' WHERE id = '{id}';
            INSERT INTO identity.credentials (user_id, password_hash, password_changed_at)
            VALUES ('{id}', '{stored}', now() - interval '1 day')
            """);

        using var response = await accounts.CompleteAsync(token, displayName: "Owner");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True(await HasPasswordAsync(email, AccountSystem.Password));
        Assert.False(await HasPasswordAsync(email, OtherPassword));
        Assert.True(await accounts.QueryAsync<bool>(
            $"SELECT display_name = 'Owner' AND password_changed_at > now() - interval '1 hour' FROM identity.users JOIN identity.credentials ON user_id = id WHERE id = '{id}'"));
    }

    [Fact]
    public async Task Token_is_stored_only_as_its_hash_and_expires_after_24_hours()
    {
        var (email, token) = await accounts.RegisterNewAsync();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

        var hours = await accounts.QueryAsync<double>(
            $"""
            SELECT extract(epoch FROM expires_at - created_at)::float8 / 3600 FROM identity.verification_tokens
             WHERE token_hash = '\x{hash}' AND user_id = '{await accounts.UserIdAsync(email)}'
            """);

        Assert.Equal(24, hours, tolerance: 0.01);
    }

    [Fact]
    public async Task Given_a_used_link_returns_410_and_keeps_the_password()
    {
        var (email, token) = await accounts.RegisterNewAsync();
        using var first = await accounts.CompleteAsync(token);

        using var second = await accounts.CompleteAsync(token, OtherPassword);

        Assert.Equal(HttpStatusCode.Gone, second.StatusCode);
        Assert.True(await HasPasswordAsync(email, AccountSystem.Password));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Given_the_same_link_many_times_at_once_accepts_it_once(bool isSameUsername)
    {
        var (email, token) = await accounts.RegisterNewAsync();
        var username = AccountSystem.NewUsername();
        string PasswordOf(int index) => $"{OtherPassword} {index}";

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(index =>
            accounts.CompleteAsync(token, PasswordOf(index), isSameUsername ? username : null)));

        var winner = Assert.Single(Enumerable.Range(0, 10), index => responses[index].StatusCode == HttpStatusCode.NoContent);
        Assert.Equal(9, responses.Count(response => response.StatusCode == HttpStatusCode.Gone));
        Assert.True(await HasPasswordAsync(email, PasswordOf(winner)));
        Assert.Equal(1, await CountVerifiedEventsAsync(await accounts.UserIdAsync(email)));
    }

    [Theory]
    [InlineData("expires_at = now() - interval '1 second'")]
    [InlineData("purpose = 'password_reset'")]
    public async Task Given_an_expired_link_or_one_for_another_purpose_returns_410_and_changes_nothing(string change)
    {
        var (email, token) = await accounts.RegisterNewAsync();
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.verification_tokens SET {change} WHERE user_id = '{await accounts.UserIdAsync(email)}'");

        using var response = await accounts.CompleteAsync(token);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        await AssertUntouchedAsync(email);
    }

    [Theory]
    [InlineData("unknown", HttpStatusCode.Gone)]
    [InlineData("không phải token", HttpStatusCode.Gone)]
    [InlineData(null, HttpStatusCode.BadRequest)]
    public async Task Given_no_real_token_is_refused(string? token, HttpStatusCode expected)
    {
        using var response = await accounts.CompleteAsync(token);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Given_no_real_token_does_no_expensive_work_and_does_not_tell_whether_a_username_is_taken()
    {
        var hasher = new CountingHasher();
        var api = accounts.Start("api", services => services.AddSingleton<IPasswordHasher>(hasher));
        var username = await RegisterUsernameAsync();
        var checks = accounts.Breaches.Requests.Count;
        api.Services.GetRequiredService<PasswordWork>(); // Makes one hash of its own when it is created.
        var hashes = hasher.Count;

        using var taken = await accounts.CompleteAsync("unknown", username: username, api: api);
        using var breached = await accounts.CompleteAsync("unknown", BreachService.BreachedPassword, api: api);

        Assert.Equal(HttpStatusCode.Gone, taken.StatusCode);
        Assert.Equal(HttpStatusCode.Gone, breached.StatusCode);
        Assert.Equal(hashes, hasher.Count);
        Assert.Equal(checks, accounts.Breaches.Requests.Count);
    }

    public static TheoryData<string, string> RejectedPasswords => new()
    {
        { "eleven char", "password.too_short" },
        { "👍👍👍👍👍👍👍👍👍👍👍", "password.too_short" }, // 11 characters in 22 UTF-16 units.
        { new string('x', 129), "password.too_long" },
        { BreachService.BreachedPassword, "password.breached" },
    };

    [Theory]
    [MemberData(nameof(RejectedPasswords))]
    public async Task Given_a_rejected_password_names_the_reason_and_the_link_stays_valid(string password, string code)
    {
        var (email, token) = await accounts.RegisterNewAsync();

        using var rejected = await accounts.CompleteAsync(token, password);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(code, await CodeAsync(rejected));
        await AssertUntouchedAsync(email);
        using var response = await accounts.CompleteAsync(token);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Breach_service_learns_only_five_characters_of_the_hash()
    {
        var (_, token) = await accounts.RegisterNewAsync();

        using var response = await accounts.CompleteAsync(token, BreachService.BreachedPassword);

        var hash = BreachService.Hash(BreachService.BreachedPassword);
        Assert.Contains(accounts.Breaches.Requests, request => request.StartsWith($"/range/{hash[..5]} ", StringComparison.Ordinal));
        Assert.DoesNotContain(accounts.Breaches.Requests, request =>
            request.Contains(hash[5..], StringComparison.OrdinalIgnoreCase)
            || request.Contains("traceparent", StringComparison.OrdinalIgnoreCase));
    }

    public static TheoryData<string, string> UnusableAnswers => new()
    {
        { "error", "" }, { "text", "<html>Sign in to this network</html>" }, { "text", "" }, { "slow", "" },
    };

    [Theory]
    [MemberData(nameof(UnusableAnswers))]
    public async Task Given_no_usable_answer_from_the_breach_service_the_link_stays_valid_and_no_attempt_is_used_up(
        string kind, string text)
    {
        var api = accounts.Start(
            "api",
            ("BreachedPasswords:TimeoutMilliseconds", "500"),
            ("RateLimits:CompleteRegistrationPerUser:Permits", "1"),
            ("RateLimits:CompleteRegistrationPerUser:Seconds", "86400"));
        var (email, token) = await accounts.RegisterNewAsync();
        accounts.Breaches.Answer = _ => kind switch
        {
            "error" => Results.StatusCode(500),
            "slow" => new SlowResult(),
            _ => Results.Text(text),
        };
        try
        {
            using var refused = await accounts.CompleteAsync(token, api: api);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.NotNull(refused.Headers.RetryAfter);
            await AssertUntouchedAsync(email);
        }
        finally
        {
            accounts.Breaches.Answer = BreachService.Normal;
        }

        using var response = await accounts.CompleteAsync(token, api: api);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Given_a_username_that_is_taken_returns_409_and_the_link_stays_valid()
    {
        var username = await RegisterUsernameAsync();
        var (email, token) = await accounts.RegisterNewAsync();

        using var conflict = await accounts.CompleteAsync(token, username: username);

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("username.taken", await CodeAsync(conflict));
        await AssertUntouchedAsync(email);
        using var response = await accounts.CompleteAsync(token);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Given_two_accounts_that_want_one_username_at_once_only_one_gets_it()
    {
        for (var round = 0; round < 5; round++)
        {
            var (first, second) = (await accounts.RegisterNewAsync(), await accounts.RegisterNewAsync());
            var username = AccountSystem.NewUsername();

            var responses = await Task.WhenAll(
                accounts.CompleteAsync(first.Token, username: username),
                accounts.CompleteAsync(second.Token, username: username));

            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
            var loser = responses[0].StatusCode == HttpStatusCode.Conflict ? first : second;
            await AssertUntouchedAsync(loser.Email);
            using var retry = await accounts.CompleteAsync(loser.Token);
            Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        }
    }

    public static TheoryData<string, string> InvalidFields => new()
    {
        { "\"display_name\":\"A\",\"username\":\"abc\"", "/password" },
        { "\"password\":\"correct horse battery\\ufffe\",\"display_name\":\"A\",\"username\":\"abc\"", "/password" },
        { "\"password\":\"correct horse battery staple\",\"username\":\"abc\"", "/display_name" },
        { "\"password\":\"correct horse battery staple\",\"display_name\":\"  \",\"username\":\"abc\"", "/display_name" },
        { "\"password\":\"correct horse battery staple\",\"display_name\":\"a\\u0000b\",\"username\":\"abc\"", "/display_name" },
        { "\"password\":\"correct horse battery staple\",\"display_name\":\"A\"", "/username" },
        { "\"password\":\"correct horse battery staple\",\"display_name\":\"A\",\"username\":\"Ánh\"", "/username" },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Given_an_invalid_field_names_it_and_the_link_stays_valid(string fields, string field)
    {
        var (email, token) = await accounts.RegisterNewAsync();
        using var content = new StringContent($$"""{"token":"{{token}}",{{fields}}}""", null, "application/json");

        using var response = await accounts.Api.Client.PostAsync(
            "/v1/auth/verify-email", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
        await AssertUntouchedAsync(email);
        using var retry = await accounts.CompleteAsync(token);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
    }

    [Fact]
    public async Task Given_too_many_attempts_with_one_account_returns_429_and_the_link_stays_valid()
    {
        // Whoever has a link could otherwise try out which usernames exist, and make the server hash passwords.
        var api = accounts.Start(
            "api",
            ("RateLimits:CompleteRegistrationPerUser:Permits", "1"),
            ("RateLimits:CompleteRegistrationPerUser:Seconds", "86400"));
        var username = await RegisterUsernameAsync();
        var (email, token) = await accounts.RegisterNewAsync();
        using var used = await accounts.CompleteAsync(token, username: username, api: api);

        using var limited = await accounts.CompleteAsync(token, username: username, api: api);

        Assert.Equal(HttpStatusCode.Conflict, used.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        await AssertUntouchedAsync(email);
    }

    [Fact]
    public async Task Given_the_email_is_entered_again_both_links_work_until_one_is_used()
    {
        var (email, oldToken) = await accounts.RegisterNewAsync();

        using var again = await accounts.RegisterAsync(email);

        var newToken = AccountSystem.TokenIn((await accounts.MailsAsync(email, 2))[0]);
        Assert.NotEqual(oldToken, newToken);
        using var verified = await accounts.CompleteAsync(oldToken);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var other = await accounts.CompleteAsync(newToken);
        Assert.Equal(HttpStatusCode.Gone, other.StatusCode);
        Assert.Equal(0, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM identity.verification_tokens WHERE user_id = '{await accounts.UserIdAsync(email)}' AND used_at IS NULL"));
    }

    private IPasswordHasher Hasher => accounts.Api.Services.GetRequiredService<IPasswordHasher>();

    private async Task<bool> HasPasswordAsync(string email, string password) =>
        Hasher.Verify(password, (await accounts.PasswordHashAsync(email))!);

    private async Task AssertUntouchedAsync(string email)
    {
        Assert.Equal("unverified", await accounts.StatusAsync(email));
        Assert.Null(await accounts.PasswordHashAsync(email));
        Assert.True(await accounts.QueryAsync<bool>(
            $"SELECT username IS NULL AND display_name IS NULL FROM identity.users WHERE id = '{await accounts.UserIdAsync(email)}'"));
    }

    private Task<long> CountVerifiedEventsAsync(Guid user) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{user}' AND type = 'chatcore.identity.user.email_verified.v1'");

    /// <summary>A username that an active account has.</summary>
    private async Task<string> RegisterUsernameAsync()
    {
        var username = AccountSystem.NewUsername();
        using var response = await accounts.CompleteAsync((await accounts.RegisterNewAsync()).Token, username: username);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return username;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString();

    private sealed class CountingHasher : IPasswordHasher
    {
        private int _count;

        public int Count => _count;

        public string Hash(string password)
        {
            Interlocked.Increment(ref _count);
            return "$argon2id$test";
        }

        public bool Verify(string password, string hash) => throw new NotSupportedException();
    }

    private sealed class SlowResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => Task.Delay(TimeSpan.FromSeconds(60), httpContext.RequestAborted);
    }
}
