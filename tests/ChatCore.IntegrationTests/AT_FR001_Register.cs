using System.Net;
using System.Text.Json;
using ChatCore.Identity.Application.Ports;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-001: register by e-mail; the answer never tells whether the address has an account (TH-11).</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR001_Register(AccountSystem accounts)
{
    [Fact]
    public async Task Given_an_unused_email_creates_an_unverified_account_and_sends_a_verification_email()
    {
        var email = AccountSystem.NewEmail();

        using var response = await accounts.RegisterAsync(email);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("unverified", await accounts.StatusAsync(email));
        var mail = Assert.Single(await accounts.MailsAsync(email, 1));
        Assert.Equal(email, mail.To);
        Assert.Equal("Verify your email address", mail.Subject);
        AccountSystem.TokenIn(mail);
        // Whoever registers chooses the name, so it must not reach the mailbox of somebody else.
        Assert.DoesNotContain("Nguyễn", mail.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Given_the_locale_vi_writes_in_Vietnamese()
    {
        var email = AccountSystem.NewEmail();

        using var response = await accounts.RegisterAsync(email, locale: "vi");

        var mail = Assert.Single(await accounts.MailsAsync(email, 1));
        Assert.Equal("Xác minh địa chỉ email của bạn", mail.Subject);
        AccountSystem.TokenIn(mail);
    }

    [Fact]
    public async Task Given_an_existing_email_answers_the_same_and_tells_its_owner()
    {
        var email = AccountSystem.NewEmail();
        using var first = await accounts.RegisterAsync(email);
        await accounts.MailsAsync(email, 1);
        var hash = await PasswordHashAsync(email);

        // Another spelling and another password.
        using var second = await accounts.RegisterAsync(email.ToUpperInvariant(), "another good password");

        Assert.Equal(await DescribeAsync(first), await DescribeAsync(second));
        var mails = await accounts.MailsAsync(email, 2);
        Assert.Equal("Someone tried to register with your email address", mails[0].Subject);
        Assert.DoesNotContain("token", mails[0].Text, StringComparison.Ordinal);
        Assert.Equal(hash, await PasswordHashAsync(email));
        Assert.Equal(1, await CountUsersAsync(email));
    }

    [Fact]
    public async Task Existing_email_costs_the_same_work_as_a_new_one()
    {
        // Time itself is too noisy for a test. What takes time is the hash and the statements of the transaction.
        var hasher = new CountingHasher();
        var api = accounts.Start("api", services => services.AddSingleton<IPasswordHasher>(hasher));
        var email = AccountSystem.NewEmail();
        using var warmUp = await RegisterAsync(AccountSystem.NewEmail(), NewTrace());
        var (fresh, existing) = (NewTrace(), NewTrace());

        using var first = await RegisterAsync(email, fresh);
        Assert.Equal(2, hasher.Count);
        using var second = await RegisterAsync(email, existing);

        Assert.Equal(3, hasher.Count);
        Assert.NotEqual(0, Statements(fresh));
        Assert.Equal(Statements(fresh), Statements(existing));

        Task<HttpResponseMessage> RegisterAsync(string address, string trace) => accounts.PostAsync(
            "/v1/auth/register", AccountSystem.Registration(address), api: api, traceParent: $"00-{trace}-00f067aa0ba902b7-01");

        int Statements(string trace) =>
            accounts.Logs.Statements.Count(traceId => traceId == trace);

        static string NewTrace() => Cluster.NewId().ToString("N");
    }

    [Fact]
    public async Task Given_many_requests_at_once_for_one_email_creates_one_account_and_limits_the_notices()
    {
        var email = AccountSystem.NewEmail();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => accounts.RegisterAsync(email)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        Assert.Equal(1, await CountUsersAsync(email));
        await accounts.AllEventsHandledAsync();
        var mails = await accounts.ReadMailsAsync(email);
        Assert.Equal(1, mails.Count(mail => mail.Subject.StartsWith("Verify", StringComparison.Ordinal)));
        // Nobody can fill the mailbox of somebody else.
        Assert.Equal(3, mails.Count(mail => mail.Subject.StartsWith("Someone", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Given_a_breached_password_rejects_it_with_the_reason()
    {
        var email = AccountSystem.NewEmail();

        using var response = await accounts.RegisterAsync(email, BreachService.BreachedPassword);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("password.breached", await CodeAsync(response));
        Assert.Equal(0, await CountUsersAsync(email));
        // k-anonymity: only the first five characters of the hash leave the system.
        var hash = BreachService.Hash(BreachService.BreachedPassword);
        Assert.Contains(accounts.Breaches.Requests, request => request.StartsWith($"/range/{hash[..5]} ", StringComparison.Ordinal));
        Assert.DoesNotContain(accounts.Breaches.Requests, request =>
            request.Contains(hash[5..], StringComparison.OrdinalIgnoreCase)
            || request.Contains("traceparent", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("eleven char", "password.too_short")]
    [InlineData("👍👍👍👍👍👍👍👍👍👍👍", "password.too_short")] // 11 characters in 22 UTF-16 units.
    public async Task Given_a_password_that_breaks_BR002_rejects_it(string password, string code)
    {
        using var response = await accounts.RegisterAsync(AccountSystem.NewEmail(), password);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await CodeAsync(response));
    }

    [Fact]
    public async Task Given_a_password_of_more_than_128_characters_rejects_it()
    {
        using var response = await accounts.RegisterAsync(AccountSystem.NewEmail(), new string('x', 129));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("password.too_long", await CodeAsync(response));
    }

    public static TheoryData<string, string> UnusableAnswers => new()
    {
        { "error", "" }, { "text", "<html>Sign in to this network</html>" }, { "text", "" }, { "slow", "" },
    };

    [Theory]
    [MemberData(nameof(UnusableAnswers))]
    public async Task Given_no_usable_answer_from_the_breach_service_registers_nobody_and_allows_a_retry(string kind, string text)
    {
        var api = accounts.Start("api", ("BreachedPasswords:TimeoutMilliseconds", "500"));
        var email = AccountSystem.NewEmail();
        accounts.Breaches.Answer = _ => kind switch
        {
            "error" => Results.StatusCode(500),
            "slow" => new SlowResult(),
            _ => Results.Text(text),
        };
        try
        {
            using var response = await accounts.PostAsync(
                "/v1/auth/register", AccountSystem.Registration(email), api: api);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
            Assert.Equal(0, await CountUsersAsync(email));
        }
        finally
        {
            accounts.Breaches.Answer = BreachService.Normal;
        }
    }

    [Fact]
    public async Task Outage_of_the_breach_service_does_not_use_up_the_limit()
    {
        var api = accounts.Start(
            "api", ("RateLimits:RegisterPerAddress:Permits", "2"), ("RateLimits:RegisterPerAddress:Seconds", "86400"));
        await accounts.ClearAddressLimitAsync();
        accounts.Breaches.Answer = _ => Results.StatusCode(500);
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                using var refused = await RegisterAsync();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            }
        }
        finally
        {
            accounts.Breaches.Answer = BreachService.Normal;
        }

        using var response = await RegisterAsync();
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        Task<HttpResponseMessage> RegisterAsync() => accounts.PostAsync(
            "/v1/auth/register", AccountSystem.Registration(AccountSystem.NewEmail()), api: api);
    }

    [Fact]
    public async Task Given_an_existing_but_unverified_email_warns_about_the_link_that_was_sent_before()
    {
        // Whoever registered first chose the password; opening that link would activate it for them.
        var email = AccountSystem.NewEmail();
        using var first = await accounts.RegisterAsync(email);
        using var second = await accounts.RegisterAsync(email);
        var unverified = (await accounts.MailsAsync(email, 2))[0];
        using var verified = await accounts.VerifyAsync(AccountSystem.TokenIn((await accounts.MailsAsync(email, 2))[1]));

        using var third = await accounts.RegisterAsync(email);
        var active = (await accounts.MailsAsync(email, 3))[0];

        Assert.Contains("do not open", unverified.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("do not open", active.Text, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> InvalidBodies => new()
    {
        { """{"password":"correct horse battery staple","display_name":"A","locale":"en"}""", "/email" },
        { """{"email":"no-at-sign","password":"correct horse battery staple","display_name":"A","locale":"en"}""", "/email" },
        { """{"email":"a@example.test\r\nBcc: b@example.test","password":"correct horse battery staple","display_name":"A","locale":"en"}""", "/email" },
        { """{"email":"a@example.test","display_name":"A","locale":"en"}""", "/password" },
        { """{"email":"a@example.test","password":"correct horse battery\ufffe","display_name":"A","locale":"en"}""", "/password" },
        { """{"email":"a@example.test","password":"correct horse battery staple","display_name":"  ","locale":"en"}""", "/display_name" },
        { """{"email":"a@example.test","password":"correct horse battery staple","display_name":"a\u0000b","locale":"en"}""", "/display_name" },
        { """{"email":"a@example.test","password":"correct horse battery staple","display_name":"A","locale":"fr"}""", "/locale" },
        { """{"email":"a@example.test","password":"correct horse battery staple","display_name":"A"}""", "/locale" },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Given_an_invalid_field_names_it(string body, string field)
    {
        using var content = new StringContent(body, null, "application/json");
        using var response = await accounts.Api.Client.PostAsync(
            "/v1/auth/register", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    [Theory]
    [InlineData("""{"email":"a@example.test","password":"\ud800 correct horse battery","display_name":"A","locale":"en"}""")]
    [InlineData("""{"email":"a@example.test","password":"correct horse battery staple","display_name":"\ud800","locale":"en"}""")]
    [InlineData("""{"email":5}""")]
    [InlineData("null")]
    public async Task Given_text_that_is_not_valid_returns_400(string body)
    {
        using var content = new StringContent(body, null, "application/json");
        using var response = await accounts.Api.Client.PostAsync(
            "/v1/auth/register", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Given_too_many_registrations_from_one_address_returns_429_whether_the_email_exists_or_not()
    {
        var api = accounts.Start(
            "api", ("RateLimits:RegisterPerAddress:Permits", "1"), ("RateLimits:RegisterPerAddress:Seconds", "86400"));
        await accounts.ClearAddressLimitAsync();
        var email = AccountSystem.NewEmail();
        using var used = await accounts.PostAsync("/v1/auth/register", AccountSystem.Registration(email), api: api);

        using var existing = await accounts.PostAsync("/v1/auth/register", AccountSystem.Registration(email), api: api);
        using var fresh = await accounts.PostAsync(
            "/v1/auth/register", AccountSystem.Registration(AccountSystem.NewEmail()), api: api);

        Assert.All(new[] { existing, fresh }, response =>
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
        });
    }

    [Fact]
    public async Task Given_the_flag_is_off_nobody_can_register()
    {
        var api = accounts.Start("api", ("Features:accounts.registration", "false"));

        using var response = await accounts.PostAsync(
            "/v1/auth/register", AccountSystem.Registration(AccountSystem.NewEmail()), api: api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Password_is_stored_as_Argon2id_with_the_parameters_of_OWASP()
    {
        var email = AccountSystem.NewEmail();
        using var response = await accounts.RegisterAsync(email);

        Assert.StartsWith("$argon2id$v=19$m=19456,t=2,p=1$", await PasswordHashAsync(email), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Emails_passwords_and_tokens_are_in_no_log_trace_or_event()
    {
        var email = AccountSystem.NewEmail();
        var password = $"secret of {Cluster.NewId()}";
        using var first = await accounts.RegisterAsync(email, password);
        using var second = await accounts.RegisterAsync(email, password);
        var token = AccountSystem.TokenIn((await accounts.MailsAsync(email, 2))[1]);
        using var verified = await accounts.VerifyAsync(token);
        using var again = await accounts.VerifyAsync(token);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        Assert.Equal(HttpStatusCode.Gone, again.StatusCode);
        await accounts.AllEventsHandledAsync();

        var hash = BreachService.Hash(password);
        string[] forbidden = [email, email.Split('@')[0], password, token, $"range/{hash[..5]}"];
        Assert.NotEmpty(accounts.Logs.Entries);
        Assert.All(forbidden, secret => Assert.DoesNotContain(
            accounts.Logs.Entries, entry => entry.Contains(secret, StringComparison.OrdinalIgnoreCase)));
        var events = await accounts.QueryAsync<string>("SELECT string_agg(payload::text, ' ') FROM platform.outbox_events");
        Assert.All(forbidden, secret => Assert.DoesNotContain(secret, events!, StringComparison.OrdinalIgnoreCase));
    }

    private Task<string?> PasswordHashAsync(string email) => accounts.QueryAsync<string>(
        $"SELECT password_hash FROM identity.credentials JOIN identity.users ON id = user_id WHERE lower(email::text) = lower('{email}')");

    private Task<long> CountUsersAsync(string email) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM identity.users WHERE lower(email::text) = lower('{email}')");

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString();

    private static async Task<string> DescribeAsync(HttpResponseMessage response) => JsonSerializer.Serialize(new
    {
        response.StatusCode,
        Headers = response.Headers.Concat(response.Content.Headers).Where(header => header.Key != "Date"),
        Body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
    });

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
