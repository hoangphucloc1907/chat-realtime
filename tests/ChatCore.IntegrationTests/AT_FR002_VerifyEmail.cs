using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace ChatCore.IntegrationTests;

/// <summary>FR-002, SEC-041: the link works once and for 24 hours; it can be sent again five times.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR002_VerifyEmail(AccountSystem accounts)
{
    [Fact]
    public async Task Given_a_valid_link_activates_the_account()
    {
        var (email, token) = await RegisterAsync();

        using var response = await accounts.VerifyAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("active", await accounts.StatusAsync(email));
        var id = await accounts.UserIdAsync(email);
        Assert.True(await accounts.QueryAsync<bool>(
            $"SELECT email_verified_at IS NOT NULL FROM identity.users WHERE id = '{id}'"));
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{id}' AND type = 'chatcore.identity.user.email_verified.v1'"));
    }

    [Fact]
    public async Task Token_is_stored_only_as_its_hash_and_expires_after_24_hours()
    {
        var (email, token) = await RegisterAsync();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

        var hours = await accounts.QueryAsync<double>(
            $"""
            SELECT extract(epoch FROM expires_at - created_at)::float8 / 3600 FROM identity.verification_tokens
             WHERE token_hash = '\x{hash}' AND user_id = '{await accounts.UserIdAsync(email)}'
            """);

        Assert.Equal(24, hours, tolerance: 0.01);
    }

    [Fact]
    public async Task Given_a_used_link_returns_410()
    {
        var (_, token) = await RegisterAsync();
        using var first = await accounts.VerifyAsync(token);

        using var second = await accounts.VerifyAsync(token);

        Assert.Equal(HttpStatusCode.Gone, second.StatusCode);
    }

    [Fact]
    public async Task Given_the_same_link_many_times_at_once_accepts_it_once()
    {
        var (email, token) = await RegisterAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => accounts.VerifyAsync(token)));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(9, responses.Count(response => response.StatusCode == HttpStatusCode.Gone));
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{await accounts.UserIdAsync(email)}' AND type LIKE '%email_verified%'"));
    }

    [Fact]
    public async Task Given_an_expired_link_returns_410_and_changes_nothing()
    {
        var (email, token) = await RegisterAsync();
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.verification_tokens SET expires_at = now() - interval '1 second' WHERE user_id = '{await accounts.UserIdAsync(email)}'");

        using var response = await accounts.VerifyAsync(token);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Equal("unverified", await accounts.StatusAsync(email));
    }

    [Fact]
    public async Task Given_a_token_for_another_purpose_returns_410()
    {
        var (email, token) = await RegisterAsync();
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.verification_tokens SET purpose = 'password_reset' WHERE user_id = '{await accounts.UserIdAsync(email)}'");

        using var response = await accounts.VerifyAsync(token);

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
    }

    [Theory]
    [InlineData("unknown", HttpStatusCode.Gone)]
    [InlineData("không phải token", HttpStatusCode.Gone)]
    [InlineData(null, HttpStatusCode.BadRequest)]
    public async Task Given_no_real_token_is_refused(string? token, HttpStatusCode expected)
    {
        using var response = await accounts.VerifyAsync(token);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Given_a_request_to_resend_sends_a_new_link_and_using_one_link_ends_the_others()
    {
        var (email, oldToken) = await RegisterAsync();
        var user = await accounts.UserIdAsync(email);

        using var response = await ResendAsync(user);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var newToken = AccountSystem.TokenIn((await accounts.MailsAsync(email, 2))[0]);
        Assert.NotEqual(oldToken, newToken);
        using var verified = await accounts.VerifyAsync(newToken);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var old = await accounts.VerifyAsync(oldToken);
        Assert.Equal(HttpStatusCode.Gone, old.StatusCode);
        Assert.Equal(0, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM identity.verification_tokens WHERE user_id = '{user}' AND used_at IS NULL"));
    }

    [Fact]
    public async Task Given_a_sixth_request_to_resend_returns_429()
    {
        var (email, _) = await RegisterAsync();
        var user = await accounts.UserIdAsync(email);
        for (var index = 0; index < 5; index++)
        {
            using var allowed = await ResendAsync(user);
            Assert.Equal(HttpStatusCode.Accepted, allowed.StatusCode);
        }

        using var response = await ResendAsync(user);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(6, (await accounts.MailsAsync(email, 6)).Count);
    }

    [Fact]
    public async Task Given_a_verified_account_resending_sends_nothing()
    {
        var (email, token) = await RegisterAsync();
        using var verified = await accounts.VerifyAsync(token);

        using var response = await ResendAsync(await accounts.UserIdAsync(email));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await accounts.AllEventsHandledAsync();
        Assert.Single(await accounts.ReadMailsAsync(email));
    }

    [Fact]
    public async Task Given_no_access_token_resending_returns_401()
    {
        using var response = await accounts.PostAsync("/v1/auth/verify-email/resend", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private Task<HttpResponseMessage> ResendAsync(Guid user) =>
        accounts.PostAsync("/v1/auth/verify-email/resend", null, user);

    private async Task<(string Email, string Token)> RegisterAsync()
    {
        var email = AccountSystem.NewEmail();
        using var response = await accounts.RegisterAsync(email);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (email, AccountSystem.TokenIn(Assert.Single(await accounts.MailsAsync(email, 1))));
    }
}
