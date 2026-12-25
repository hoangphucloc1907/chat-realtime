using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatCore.Identity.Application;
using ChatCore.Identity.Application.Ports;
using ChatCore.Identity.Contracts;
using ChatCore.Platform.Events;
using ChatCore.Platform.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>
/// FR-005, SEC-041: a forgotten password is replaced with a link that works once and for an hour; afterwards neither the old
/// password nor any old session is worth anything. Nobody learns whether an address has an account (TH-11).
/// </summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR005_ResetPassword(AccountSystem accounts)
{
    private const string NewPassword = "a new and better password";

    [Fact]
    public async Task Given_a_link_sets_the_password_ends_every_session_and_tells_the_owner()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var phone = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var laptop = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var token = await accounts.RequestResetAsync(email);

        using var response = await accounts.ResetAsync(token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        foreach (var session in new[] { phone, laptop })
        {
            await accounts.AssertEndedAsync(session, "password_changed");
        }

        await accounts.AssertPasswordAsync(email, NewPassword, AccountSystem.Password);
        var user = phone.UserId;
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.password.reset' AND actor_type = 'user' AND actor_id = '{user}' AND target_id = '{user}'"));
        Assert.Equal(2, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.session.revoked' AND metadata->>'user_id' = '{user}' AND metadata->>'reason' = 'password_changed'"));
        var notice = (await accounts.MailsAsync(email, 3))[0];
        Assert.Equal("Your chat-core password was changed", notice.Subject);
        Assert.DoesNotContain("token", notice.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("en", "Set a new chat-core password", "Your chat-core password was changed")]
    [InlineData("vi", "Đặt lại mật khẩu chat-core của bạn", "Mật khẩu chat-core của bạn vừa được thay đổi")]
    public async Task Emails_are_in_the_language_of_the_account(string locale, string link, string notice)
    {
        var email = await accounts.RegisterVerifiedAsync();
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.users SET locale = '{locale}' WHERE id = '{await accounts.UserIdAsync(email)}'");

        using var response = await accounts.ResetAsync(await accounts.RequestResetAsync(email), NewPassword);

        Assert.Equal([notice, link], (await accounts.MailsAsync(email, 3)).Take(2).Select(mail => mail.Subject));
    }

    [Fact]
    public async Task Token_is_stored_only_as_its_hash_and_expires_after_an_hour()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

        var minutes = await accounts.QueryAsync<double>(
            $"""
            SELECT extract(epoch FROM expires_at - created_at)::float8 / 60 FROM identity.verification_tokens
             WHERE token_hash = '\x{hash}' AND purpose = 'password_reset' AND user_id = '{await accounts.UserIdAsync(email)}'
            """);

        Assert.Equal(60, minutes, tolerance: 0.1);
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.verification_tokens SET expires_at = now() - interval '1 second' WHERE token_hash = '\\x{hash}'");
        using var expired = await accounts.ResetAsync(token, NewPassword);
        Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        await accounts.AssertPasswordAsync(email, AccountSystem.Password, NewPassword);
    }

    [Fact]
    public async Task Any_email_gets_the_same_answer_after_the_same_work_and_only_an_active_account_a_link()
    {
        var active = await accounts.RegisterVerifiedAsync();
        var (unverified, _) = await accounts.RegisterNewAsync();
        var locked = await WithStatusAsync("locked");
        var closing = await WithStatusAsync("pending_deletion");
        var cases = new[] { active, active.ToUpperInvariant(), unverified, locked, closing, AccountSystem.NewEmail() };
        using var warmUp = await accounts.ForgotAsync(AccountSystem.NewEmail());

        var answers = new HashSet<string>();
        foreach (var email in cases)
        {
            var trace = Cluster.NewId().ToString("N");
            using var response = await accounts.PostAsync(
                "/v1/auth/password/forgot", new { email }, traceParent: $"00-{trace}-00f067aa0ba902b7-01");
            answers.Add(string.Join('\n',
                await DescribeAsync(response), accounts.Logs.Statements.Count(traceId => traceId == trace)));
        }

        Assert.StartsWith("""{"StatusCode":202""", Assert.Single(answers), StringComparison.Ordinal);
        await accounts.AllEventsHandledAsync();
        Assert.Equal(3, (await accounts.ReadMailsAsync(active)).Count); // The registration, and one for each spelling.
        foreach (var email in new[] { unverified, locked, closing })
        {
            Assert.Single(await accounts.ReadMailsAsync(email)); // The one of the registration.
        }

        Assert.Empty(await accounts.ReadMailsAsync(cases[^1]));

        async Task<string> WithStatusAsync(string status)
        {
            var email = await accounts.RegisterVerifiedAsync();
            await SetStatusAsync(email, status);
            return email;
        }
    }

    [Fact]
    public async Task Newest_link_replaces_the_earlier_ones()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var first = await accounts.RequestResetAsync(email);
        var second = await accounts.RequestResetAsync(email);
        await accounts.AllEventsHandledAsync();

        using var old = await accounts.ResetAsync(first, NewPassword);
        using var current = await accounts.ResetAsync(second, NewPassword);

        Assert.Equal(HttpStatusCode.Gone, old.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
    }

    [Fact]
    public async Task Given_the_email_with_a_newer_link_cannot_be_sent_the_earlier_link_still_works()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);
        await accounts.AllEventsHandledAsync();

        var user = await accounts.UserIdAsync(email);
        await Assert.ThrowsAsync<IOException>(() => MailerWith(new BrokenSender()).HandleAsync(
            Requested(user, TimeProvider.System.GetUtcNow().UtcDateTime.AddMinutes(1)),
            TestContext.Current.CancellationToken));
        using var response = await accounts.ResetAsync(token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Given_a_request_from_before_the_last_change_of_the_password_sends_no_link()
    {
        // The worker was behind. The change was meant to make every earlier link useless.
        var email = await accounts.RegisterVerifiedAsync();
        var sender = new RecordingSender();
        var user = await accounts.UserIdAsync(email);
        var changed = await accounts.QueryAsync<DateTime>(
            $"SELECT password_changed_at FROM identity.credentials WHERE user_id = '{user}'");

        await MailerWith(sender).HandleAsync(
            Requested(user, changed.AddSeconds(-1)), TestContext.Current.CancellationToken);
        Assert.Equal(0, sender.Count);
        await MailerWith(sender).HandleAsync(
            Requested(user, changed.AddSeconds(1)), TestContext.Current.CancellationToken);
        Assert.Equal(1, sender.Count);
    }

    [Fact]
    public async Task Given_many_requests_at_once_sends_at_most_five_links_and_only_one_works()
    {
        var email = await accounts.RegisterVerifiedAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => accounts.ForgotAsync(email)));

        // Beyond the limit the answer stays the same, or it would show that the account exists.
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        await accounts.AllEventsHandledAsync();
        Assert.Equal(6, (await accounts.ReadMailsAsync(email)).Count);
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM identity.verification_tokens WHERE user_id = '{await accounts.UserIdAsync(email)}' AND purpose = 'password_reset' AND used_at IS NULL"));
    }

    [Fact]
    public async Task Given_too_many_requests_from_one_address_returns_429_whether_the_email_exists_or_not()
    {
        var api = accounts.Start(
            "api",
            ("RateLimits:ForgotPasswordPerAddress:Permits", "1"),
            ("RateLimits:ForgotPasswordPerAddress:Seconds", "86400"));
        await accounts.ClearAddressLimitAsync("forgot_password_per_address");
        var email = await accounts.RegisterVerifiedAsync();
        using var used = await accounts.ForgotAsync(email, api);

        using var existing = await accounts.ForgotAsync(email, api);
        using var unknown = await accounts.ForgotAsync(AccountSystem.NewEmail(), api);

        Assert.Equal(HttpStatusCode.Accepted, used.StatusCode);
        Assert.All(new[] { existing, unknown }, response =>
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
        });
        await accounts.ClearAddressLimitAsync("forgot_password_per_address");
    }

    [Fact]
    public async Task Given_the_flag_is_off_nobody_gets_a_link_but_links_already_sent_work()
    {
        var api = accounts.Start("api", ("Features:accounts.password_reset", "false"));
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);

        using var refused = await accounts.ForgotAsync(email, api);
        using var reset = await accounts.ResetAsync(token, NewPassword, api: api);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("pending_deletion")]
    public async Task Given_an_account_suspended_since_the_email_the_link_does_not_work(string status)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);
        await SetStatusAsync(email, status);

        using var response = await accounts.ResetAsync(token, NewPassword);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
    }

    [Fact]
    public async Task Links_of_the_two_kinds_of_email_are_not_interchangeable()
    {
        var (_, verification) = await accounts.RegisterNewAsync();
        var reset = await accounts.RequestResetAsync(await accounts.RegisterVerifiedAsync());

        using var asReset = await accounts.ResetAsync(verification, NewPassword);
        using var asVerification = await accounts.CompleteAsync(reset);

        Assert.Equal(HttpStatusCode.Gone, asReset.StatusCode);
        Assert.Equal(HttpStatusCode.Gone, asVerification.StatusCode);
    }

    public static TheoryData<string, string> RejectedPasswords => new()
    {
        { "eleven char", "password.too_short" },
        { new string('x', 129), "password.too_long" },
        { BreachService.BreachedPassword, "password.breached" },
    };

    [Theory]
    [MemberData(nameof(RejectedPasswords))]
    public async Task Given_a_rejected_password_names_the_reason_and_the_link_stays_valid(string password, string code)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);

        using var rejected = await accounts.ResetAsync(token, password);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(code, (await FLOW_F02_SendAcrossGateways.ReadAsync(rejected)).GetProperty("code").GetString());
        using var response = await accounts.ResetAsync(token, NewPassword);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Given_no_answer_from_the_breach_service_the_link_stays_valid_and_no_attempt_is_used_up()
    {
        var api = accounts.Start(
            "api", ("RateLimits:ResetPasswordPerUser:Permits", "1"), ("RateLimits:ResetPasswordPerUser:Seconds", "86400"));
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);
        accounts.Breaches.Answer = _ => Results.StatusCode(500);
        try
        {
            using var refused = await accounts.ResetAsync(token, NewPassword, api: api);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.NotNull(refused.Headers.RetryAfter);
        }
        finally
        {
            accounts.Breaches.Answer = BreachService.Normal;
        }

        using var rejected = await accounts.ResetAsync(token, "too short", api: api);
        using var limited = await accounts.ResetAsync(token, NewPassword, api: api);
        await accounts.ClearLimitAsync("reset_password_per_user", $"{await accounts.UserIdAsync(email)}");
        using var later = await accounts.ResetAsync(token, NewPassword, api: api);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, later.StatusCode); // The link has stayed valid.
    }

    [Theory]
    [InlineData("""{"new_password":"a new and better password"}""", "/token")]
    [InlineData("""{"token":"x"}""", "/new_password")]
    [InlineData("""{"token":"x","new_password":"a new and better password","device":{}}""", "/device/name")]
    [InlineData("""{"token":"x","new_password":"a new and better password","device":{"name":"a\nb"}}""", "/device/name")]
    [InlineData("""{"token":"x","new_password":"not a character \ufffe"}""", "/new_password")]
    public async Task Given_an_invalid_field_names_it(string body, string field)
    {
        using var content = new StringContent(body, null, "application/json");
        using var response = await accounts.Api.Client.PostAsync(
            "/v1/auth/password/reset", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"email":"no-at-sign"}""")]
    public async Task Given_no_email_names_the_field(string body)
    {
        using var content = new StringContent(body, null, "application/json");
        using var response = await accounts.Api.Client.PostAsync(
            "/v1/auth/password/forgot", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Device_that_did_the_reset_gets_in_while_the_limit_for_unknown_devices_is_used_up()
    {
        var api = accounts.Start(
            "api",
            ("RateLimits:SignInPerAccountFromAnywhere:Permits", "2"),
            ("RateLimits:SignInPerAccountFromAnywhere:Seconds", "86400"));
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var guess = await accounts.SignInAsync(email, "a guess of a stranger", api: api);
        }

        var device = await DeviceAsync(await accounts.ResetAsync(token, NewPassword, new { name = "Firefox on Linux" }, api));
        using var stranger = await accounts.SignInAsync(email, NewPassword, api: api);
        var owner = await TestSession.ReadAsync(await accounts.SignInAsync(email, NewPassword, device, api));

        Assert.Equal(HttpStatusCode.TooManyRequests, stranger.StatusCode);
        Assert.Equal(device, owner.DeviceId);
        await accounts.ClearAddressLimitAsync("sign_in_per_address");
    }

    [Fact]
    public async Task Device_keeps_its_id_only_if_it_belongs_to_the_account()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var mine = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var other = await accounts.SignInNewAsync();

        var kept = await DeviceAsync(await accounts.ResetAsync(
            await accounts.RequestResetAsync(email), NewPassword, new { id = mine.DeviceId, name = "x" }));
        var replaced = await DeviceAsync(await accounts.ResetAsync(
            await accounts.RequestResetAsync(email), NewPassword, new { id = other.DeviceId, name = "x" }));

        Assert.Equal(mine.DeviceId, kept);
        Assert.NotEqual(other.DeviceId, replaced);
        Assert.Equal(other.UserId, await accounts.QueryAsync<Guid>(
            $"SELECT user_id FROM identity.devices WHERE id = '{other.DeviceId}'"));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(other.AccessToken));
    }

    [Fact]
    public async Task Emails_passwords_and_tokens_are_in_no_log_trace_audit_entry_or_event()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var (reset, changed, wrong) = ($"reset {Cluster.NewId()}", $"changed {Cluster.NewId()}", $"wrong {Cluster.NewId()}");
        var token = await accounts.RequestResetAsync(email);
        using var breached = await accounts.ResetAsync(token, BreachService.BreachedPassword);
        using var done = await accounts.ResetAsync(token, reset);
        using var again = await accounts.ResetAsync(token, reset);
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email, reset));
        using var refused = await accounts.ChangeAsync(session, wrong, changed);
        using var accepted = await accounts.ChangeAsync(session, reset, changed);
        Assert.Equal(
            [HttpStatusCode.UnprocessableEntity, HttpStatusCode.NoContent, HttpStatusCode.Gone, HttpStatusCode.Unauthorized, HttpStatusCode.NoContent],
            new[] { breached, done, again, refused, accepted }.Select(response => response.StatusCode));
        await accounts.AllEventsHandledAsync();

        string[] forbidden = [email, email.Split('@')[0], reset, changed, wrong, token, BreachService.BreachedPassword];
        Assert.All(forbidden, secret => Assert.DoesNotContain(
            accounts.Logs.Entries, entry => entry.Contains(secret, StringComparison.OrdinalIgnoreCase)));
        var stored = await accounts.QueryAsync<string>(
            """
            SELECT (SELECT string_agg(payload::text, ' ') FROM platform.outbox_events)
                || (SELECT string_agg(a::text, ' ') FROM platform.audit_logs a)
            """);
        Assert.All(forbidden, secret => Assert.DoesNotContain(secret, stored!, StringComparison.OrdinalIgnoreCase));
    }

    private IdentityMailer MailerWith(IEmailSender sender)
    {
        var services = accounts.Api.Services;
        return new IdentityMailer(
            services.GetRequiredService<IAccountStore>(),
            sender,
            new AccountEmails(services.GetRequiredService<PublicOptions>()),
            services.GetRequiredService<IRateLimiter>(),
            services.GetRequiredService<IdentityMetrics>(),
            TimeProvider.System);
    }

    private static CloudEvent<UserPasswordResetRequestedV1> Requested(Guid user, DateTime time) => new()
    {
        SpecVersion = "1.0",
        Id = Cluster.NewId(),
        Source = "/chat-core/identity",
        Type = UserPasswordResetRequestedV1.EventType,
        Subject = user,
        Time = time,
        DataContentType = "application/json",
        DataSchema = "",
        Data = new UserPasswordResetRequestedV1(user),
    };

    private sealed class BrokenSender : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken) =>
            throw new IOException("The mail server does not answer.");
    }

    private sealed class RecordingSender : IEmailSender
    {
        public int Count { get; private set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            Count++;
            return Task.CompletedTask;
        }
    }

    private Task SetStatusAsync(string email, string status) => accounts.System.ExecuteAsync(
        $"UPDATE identity.users SET status = '{status}' WHERE lower(email::text) = lower('{email}')");

    private static async Task<Guid> DeviceAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken))
                .GetProperty("device_id").GetGuid();
        }
    }

    private static async Task<string> DescribeAsync(HttpResponseMessage response) => JsonSerializer.Serialize(new
    {
        response.StatusCode,
        Headers = response.Headers.Concat(response.Content.Headers).Where(header => header.Key != "Date"),
        Body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
    });
}
