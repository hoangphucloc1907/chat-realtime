using System.Net;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>FR-001: register by e-mail; the answer never tells whether the address has an account (TH-11).</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR001_Register(AccountSystem accounts)
{
    [Fact]
    public async Task Given_an_unused_email_creates_an_unverified_account_without_a_password_and_sends_a_link()
    {
        var email = AccountSystem.NewEmail();

        using var response = await accounts.RegisterAsync(email);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("unverified", await accounts.StatusAsync(email));
        Assert.Null(await accounts.PasswordHashAsync(email));
        var mail = Assert.Single(await accounts.MailsAsync(email, 1));
        Assert.Equal(email, mail.To);
        Assert.Equal("Finish creating your chat-core account", mail.Subject);
        AccountSystem.TokenIn(mail);
    }

    [Fact]
    public async Task Given_a_password_and_a_name_from_whoever_registers_ignores_them()
    {
        // What a client of the earlier contract sends, or somebody who hopes to choose the password of another person.
        var email = AccountSystem.NewEmail();

        using var response = await accounts.PostAsync(
            "/v1/auth/register",
            new { email, locale = "en", password = AccountSystem.Password, display_name = "Chosen by somebody else" });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Null(await accounts.PasswordHashAsync(email));
        Assert.True(await accounts.QueryAsync<bool>(
            $"SELECT display_name IS NULL FROM identity.users WHERE id = '{await accounts.UserIdAsync(email)}'"));
        Assert.DoesNotContain("somebody else", Assert.Single(await accounts.MailsAsync(email, 1)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Given_the_locale_vi_writes_in_Vietnamese()
    {
        var email = AccountSystem.NewEmail();

        using var response = await accounts.RegisterAsync(email, locale: "vi");

        var mail = Assert.Single(await accounts.MailsAsync(email, 1));
        Assert.Equal("Hoàn tất tạo tài khoản chat-core của bạn", mail.Subject);
        AccountSystem.TokenIn(mail);
    }

    [Fact]
    public async Task Given_a_new_an_unverified_or_a_verified_email_answers_the_same()
    {
        var email = AccountSystem.NewEmail();
        var verified = await accounts.RegisterVerifiedAsync();
        var hash = await accounts.PasswordHashAsync(verified);

        using var first = await accounts.RegisterAsync(email);
        using var again = await accounts.RegisterAsync(email.ToUpperInvariant()); // Another spelling.
        using var existing = await accounts.RegisterAsync(verified);

        Assert.Equal(await DescribeAsync(first), await DescribeAsync(again));
        Assert.Equal(await DescribeAsync(first), await DescribeAsync(existing));
        // Only the owner of the mailbox sees the difference: another link, or a notice without one.
        var links = await accounts.MailsAsync(email, 2);
        Assert.NotEqual(AccountSystem.TokenIn(links[0]), AccountSystem.TokenIn(links[1]));
        var notice = (await accounts.MailsAsync(verified, 2))[0];
        Assert.Equal("Someone tried to register with your email address", notice.Subject);
        Assert.DoesNotContain("token", notice.Text, StringComparison.Ordinal);
        Assert.Equal(hash, await accounts.PasswordHashAsync(verified));
        Assert.Equal(1, await CountUsersAsync(email));
        Assert.Equal(1, await CountUsersAsync(verified));
    }

    [Fact]
    public async Task Existing_email_costs_the_same_work_as_a_new_one()
    {
        // Time itself is too noisy for a test. What takes time is the statements of the transaction.
        var email = AccountSystem.NewEmail();
        var verified = await accounts.RegisterVerifiedAsync();

        var fresh = await StatementsAsync(email);
        var unverified = await StatementsAsync(email);
        var existing = await StatementsAsync(verified);

        Assert.NotEqual(0, fresh);
        Assert.Equal(fresh, unverified);
        Assert.Equal(fresh, existing);

        async Task<int> StatementsAsync(string address)
        {
            var trace = Cluster.NewId().ToString("N");
            using var response = await accounts.PostAsync(
                "/v1/auth/register", AccountSystem.Registration(address), traceParent: $"00-{trace}-00f067aa0ba902b7-01");
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return accounts.Logs.Statements.Count(traceId => traceId == trace);
        }
    }

    [Fact]
    public async Task Given_many_requests_at_once_for_one_email_creates_one_account_and_sends_at_most_five_links()
    {
        var email = AccountSystem.NewEmail();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => accounts.RegisterAsync(email)));

        // Beyond the limit the answer stays the same, or it would show that the address is waiting for its verification.
        var answers = await Task.WhenAll(responses.Select(DescribeAsync));
        Assert.Single(answers.Distinct());
        Assert.Equal(1, await CountUsersAsync(email));
        await accounts.AllEventsHandledAsync();
        var mails = await accounts.ReadMailsAsync(email);
        Assert.Equal(5, mails.Count);
        Assert.Equal(5, mails.Select(AccountSystem.TokenIn).Distinct().Count());
        Assert.Equal(5, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM identity.verification_tokens WHERE user_id = '{await accounts.UserIdAsync(email)}'"));
    }

    [Fact]
    public async Task Given_a_verified_email_many_times_limits_the_notices()
    {
        var email = await accounts.RegisterVerifiedAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => accounts.RegisterAsync(email)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        await accounts.AllEventsHandledAsync();
        // Nobody can fill the mailbox of somebody else.
        Assert.Equal(3, (await accounts.ReadMailsAsync(email))
            .Count(mail => mail.Subject.StartsWith("Someone", StringComparison.Ordinal)));
    }

    public static TheoryData<string, string> InvalidBodies => new()
    {
        { """{"locale":"en"}""", "/email" },
        { """{"email":"no-at-sign","locale":"en"}""", "/email" },
        { """{"email":"a@example.test\r\nBcc: b@example.test","locale":"en"}""", "/email" },
        { """{"email":"a@example.test","locale":"fr"}""", "/locale" },
        { """{"email":"a@example.test"}""", "/locale" },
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
    [InlineData("""{"email":"\ud800@example.test","locale":"en"}""")]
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

        // All tests come from this address, and the next one must not find the bucket empty.
        await accounts.ClearAddressLimitAsync();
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
    public async Task Emails_passwords_and_tokens_are_in_no_log_trace_or_event()
    {
        var email = AccountSystem.NewEmail();
        var password = $"secret of {Cluster.NewId()}";
        using var first = await accounts.RegisterAsync(email);
        using var second = await accounts.RegisterAsync(email);
        var mails = await accounts.MailsAsync(email, 2);
        var (token, other) = (AccountSystem.TokenIn(mails[1]), AccountSystem.TokenIn(mails[0]));
        var taken = await accounts.QueryAsync<string>(
            $"SELECT username::text FROM identity.users WHERE id = '{await accounts.UserIdAsync(await accounts.RegisterVerifiedAsync())}'");
        // Every way the request can end once the password has been read.
        using var conflict = await accounts.CompleteAsync(token, password, taken);
        using var breached = await accounts.CompleteAsync(token, BreachService.BreachedPassword);
        using var verified = await accounts.CompleteAsync(token, password);
        using var again = await accounts.CompleteAsync(token, password);
        using var third = await accounts.RegisterAsync(email);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, breached.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        Assert.Equal(HttpStatusCode.Gone, again.StatusCode);
        await accounts.AllEventsHandledAsync();

        string[] forbidden =
        [
            email, email.Split('@')[0], password, BreachService.BreachedPassword, token, other,
            $"range/{BreachService.Hash(password)[..5]}",
        ];
        Assert.NotEmpty(accounts.Logs.Entries);
        Assert.All(forbidden, secret => Assert.DoesNotContain(
            accounts.Logs.Entries, entry => entry.Contains(secret, StringComparison.OrdinalIgnoreCase)));
        var events = await accounts.QueryAsync<string>("SELECT string_agg(payload::text, ' ') FROM platform.outbox_events");
        Assert.All(forbidden, secret => Assert.DoesNotContain(secret, events!, StringComparison.OrdinalIgnoreCase));
    }

    private Task<long> CountUsersAsync(string email) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM identity.users WHERE lower(email::text) = lower('{email}')");

    private static async Task<string> DescribeAsync(HttpResponseMessage response) => JsonSerializer.Serialize(new
    {
        response.StatusCode,
        Headers = response.Headers.Concat(response.Content.Headers).Where(header => header.Key != "Date"),
        Body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
    });
}
