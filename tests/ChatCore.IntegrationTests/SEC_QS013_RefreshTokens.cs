using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>
/// QS-013, INV-03, ADR-0030: a stolen refresh token is noticed, and a client that lost an answer or sends several requests
/// at once stays signed in.
/// </summary>
[Collection(nameof(AccountTests))]
public sealed class SEC_QS013_RefreshTokens(AccountSystem accounts)
{
    [Fact]
    public async Task Refresh_replaces_the_token_and_gives_a_new_access_token()
    {
        var first = await accounts.SignInNewAsync();
        await AgeAsync(first, seconds: 300);

        var second = await RefreshAsync(first.Cookie);

        Assert.NotEqual(first.Cookie, second.Cookie);
        Assert.NotEqual(first.AccessToken, second.AccessToken);
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(first.DeviceId, second.DeviceId);
        Assert.Equal(first.Body.GetProperty("user").GetRawText(), second.Body.GetProperty("user").GetRawText());
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(second.AccessToken));
        Assert.Contains("httponly", second.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", second.SetCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Given_the_answer_got_lost_the_replaced_token_gets_the_same_new_one_for_10_seconds()
    {
        var first = await accounts.SignInNewAsync();
        await AgeAsync(first, seconds: 300);
        var lost = await RefreshAsync(first.Cookie);
        await AgeAsync(first, seconds: 8);

        var again = await RefreshAsync(first.Cookie);

        Assert.Equal(lost.Cookie, again.Cookie);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(again.AccessToken));
        await AssertActiveAsync(first);
    }

    [Fact]
    public async Task Given_the_replaced_token_after_10_seconds_ends_the_session_and_writes_an_audit_entry()
    {
        var first = await accounts.SignInNewAsync();
        await AgeAsync(first, seconds: 300);
        var second = await RefreshAsync(first.Cookie);
        await AgeAsync(first, seconds: 11);

        using var reused = await accounts.PostSessionAsync("refresh", first.Cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.False(reused.Headers.Contains("Set-Cookie"));
        await AssertEndedAsync(second, "reuse_detected");
        Assert.Equal("system|reuse_detected", await accounts.QueryAsync<string>(
            $"SELECT concat_ws('|', actor_type, metadata->>'reason') FROM platform.audit_logs WHERE action = 'auth.session.revoked' AND target_id = '{first.SessionId}'"));
        var payload = await accounts.QueryAsync<string>(
            $"SELECT payload::text FROM platform.outbox_events WHERE aggregate_id = '{first.SessionId}' AND type = 'chatcore.identity.session.revoked.v1'");
        Assert.Contains("\"reuse_detected\"", payload, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Every_earlier_token_is_recognised_not_only_the_last_one(int generation)
    {
        var session = await accounts.SignInNewAsync();
        var cookies = new List<string> { session.Cookie };
        for (var round = 0; round < 4; round++)
        {
            await AgeAsync(session, seconds: 300);
            cookies.Add((await RefreshAsync(cookies[^1])).Cookie);
        }

        Assert.Equal(5, cookies.Distinct().Count());
        await AgeAsync(session, seconds: 11);

        using var reused = await accounts.PostSessionAsync("refresh", cookies[generation]);

        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        using var current = await accounts.PostSessionAsync("refresh", cookies[^1]);
        Assert.Equal(HttpStatusCode.Unauthorized, current.StatusCode);
        Assert.Equal("reuse_detected", await ReasonAsync(session));
    }

    [Fact]
    public async Task Token_before_the_replaced_one_is_refused_within_the_10_seconds_too()
    {
        var first = await accounts.SignInNewAsync();
        await AgeAsync(first, seconds: 300);
        var second = await RefreshAsync(first.Cookie);
        await AgeAsync(first, seconds: 300);
        await RefreshAsync(second.Cookie);

        using var reused = await accounts.PostSessionAsync("refresh", first.Cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
        Assert.Equal("reuse_detected", await ReasonAsync(first));
    }

    [Fact]
    public async Task Given_many_requests_at_once_all_get_the_same_token_and_the_session_goes_on()
    {
        await using var second = accounts.Start("api"); // Two processes.
        var session = await accounts.SignInNewAsync();
        for (var round = 0; round < 5; round++)
        {
            await AgeAsync(session, seconds: 300);

            var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(index =>
                RefreshAsync(session.Cookie, index % 2 == 0 ? accounts.Api : second)));

            var cookie = Assert.Single(answers.Select(answer => answer.Cookie).Distinct());
            Assert.NotEqual(session.Cookie, cookie);
            session = answers[^1];
            await AssertActiveAsync(session);
        }
    }

    [Fact]
    public async Task Given_answers_in_the_wrong_order_the_cookie_that_stays_still_works()
    {
        // Three tabs. The second sends the old cookie at the last moment, and its answer arrives after that of the third,
        // which already used the new one.
        var old = await accounts.SignInNewAsync();
        await AgeAsync(old, seconds: 300);
        await RefreshAsync(old.Cookie);
        var late = await RefreshAsync(old.Cookie);
        var third = await RefreshAsync(late.Cookie);
        await AgeAsync(old, seconds: 19);
        var fourth = await RefreshAsync(third.Cookie);

        // The late answer overwrites the cookie of the others, and the browser uses it five minutes later.
        await AgeAsync(old, seconds: 300);
        var next = await RefreshAsync(late.Cookie);

        Assert.Equal(late.Cookie, fourth.Cookie);
        Assert.NotEqual(late.Cookie, next.Cookie);
        await AssertActiveAsync(next);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    public async Task Answer_that_does_not_replace_the_token_does_not_touch_the_cookie(int age)
    {
        // Sent just before the token is 20 seconds old, it could otherwise overwrite the cookie of the next request, which
        // does replace the token, when it arrives a few milliseconds late.
        var session = await accounts.SignInNewAsync();
        await AgeAsync(session, age);

        using var response = await accounts.PostSessionAsync("refresh", session.Cookie);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Given_no_token_or_an_unknown_one_returns_401(string? cookie)
    {
        using var response = await accounts.PostSessionAsync("refresh", cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("identity.sessions SET idle_expires_at = now()")]
    [InlineData("identity.sessions SET absolute_expires_at = now()")]
    [InlineData("identity.users SET status = 'locked'")]
    public async Task Given_an_expired_session_or_a_suspended_account_returns_401(string change)
    {
        var session = await accounts.SignInNewAsync();
        var condition = change.StartsWith("identity.users", StringComparison.Ordinal)
            ? $"id = '{session.UserId}'"
            : $"id = '{session.SessionId}'";
        await accounts.System.ExecuteAsync($"UPDATE {change} WHERE {condition}");

        using var response = await accounts.PostSessionAsync("refresh", session.Cookie);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Use_extends_the_session_but_not_beyond_90_days()
    {
        var session = await accounts.SignInNewAsync();
        await AgeAsync(session, seconds: 300);
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.sessions SET idle_expires_at = now() + interval '1 day', absolute_expires_at = now() + interval '5 days' WHERE id = '{session.SessionId}'");

        var next = await RefreshAsync(session.Cookie);

        Assert.True(await accounts.QueryAsync<bool>(
            $"SELECT idle_expires_at = absolute_expires_at FROM identity.sessions WHERE id = '{session.SessionId}'"));
        Assert.Matches("max-age=43199[0-9];", next.SetCookie);
    }

    [Theory]
    [InlineData("refresh", null)]
    [InlineData("refresh", "null")]
    [InlineData("refresh", "https://evil.test")]
    [InlineData("refresh", "http://app.test")]
    [InlineData("refresh", "http://app.test:18080.evil.test")]
    [InlineData("logout", null)]
    [InlineData("logout", "https://evil.test")]
    public async Task Request_from_another_site_is_refused_and_changes_nothing(string action, string? origin)
    {
        var session = await accounts.SignInNewAsync();
        await AgeAsync(session, seconds: 300);

        using var response = await accounts.PostSessionAsync(action, session.Cookie, session.AccessToken, origin);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        await AssertActiveAsync(session);
        Assert.NotEqual(session.Cookie, (await RefreshAsync(session.Cookie)).Cookie); // Not replaced before.
    }

    private async Task<TestSession> RefreshAsync(string cookie, RoleHost? api = null) =>
        await TestSession.ReadAsync(await accounts.PostSessionAsync("refresh", cookie, api: api), sent: cookie);

    /// <summary>Lets time pass for the current token.</summary>
    private Task AgeAsync(TestSession session, int seconds) => accounts.System.ExecuteAsync(
        $"UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '{seconds} seconds' WHERE id = '{session.SessionId}'");

    private Task<string?> ReasonAsync(TestSession session) =>
        accounts.QueryAsync<string>($"SELECT coalesce(revoke_reason, 'active') FROM identity.sessions WHERE id = '{session.SessionId}'");

    private async Task AssertActiveAsync(TestSession session)
    {
        Assert.Equal("active", await ReasonAsync(session));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken));
    }

    private async Task AssertEndedAsync(TestSession session, string reason)
    {
        Assert.Equal(reason, await ReasonAsync(session));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(session.AccessToken));
        using var response = await accounts.PostSessionAsync("refresh", session.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
