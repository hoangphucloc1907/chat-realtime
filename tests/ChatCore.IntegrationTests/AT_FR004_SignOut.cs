using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>FR-004, and the audit and privacy side of the whole flow (FR-095, NFR-030).</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR004_SignOut(AccountSystem accounts)
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)] // The access token has expired.
    [InlineData(false, true)] // A client without cookies.
    public async Task Ends_the_session_at_once_and_deletes_the_cookie(bool withCookie, bool withAccessToken)
    {
        var session = await accounts.SignInNewAsync();

        using var response = await accounts.PostSessionAsync(
            "logout", withCookie ? session.Cookie : null, withAccessToken ? session.AccessToken : null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.StartsWith($"{TestSession.CookieName.ToLowerInvariant()}=;", cookie, StringComparison.Ordinal);
        Assert.Contains("expires=thu, 01 jan 1970", cookie, StringComparison.Ordinal);
        Assert.Contains("path=/v1/auth", cookie, StringComparison.Ordinal);
        Assert.Contains("secure", cookie, StringComparison.Ordinal); // Or the browser refuses the prefix __Secure-.
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(session.AccessToken));
        using var refresh = await accounts.PostSessionAsync("refresh", session.Cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Equal($"user|{session.UserId}|logout", await accounts.QueryAsync<string>(
            $"SELECT concat_ws('|', actor_type, actor_id, metadata->>'reason') FROM platform.audit_logs WHERE action = 'auth.session.revoked' AND target_id = '{session.SessionId}'"));
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{session.SessionId}' AND type = 'chatcore.identity.session.revoked.v1'"));
    }

    [Fact]
    public async Task Leaves_the_other_sessions_of_the_user_alone()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var here = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var elsewhere = await TestSession.ReadAsync(await accounts.SignInAsync(email));

        using var response = await accounts.PostSessionAsync("logout", here.Cookie, here.AccessToken);

        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(elsewhere.AccessToken));
    }

    [Fact]
    public async Task Given_a_cookie_of_another_session_ends_both_because_the_cookie_is_deleted()
    {
        var (tab, browser) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());

        using var response = await accounts.PostSessionAsync("logout", browser.Cookie, tab.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(tab.AccessToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(browser.AccessToken));
    }

    [Fact]
    public async Task Goes_on_when_the_client_does_not_wait_for_the_answer()
    {
        // The page is left right after the click. The second session is locked, so that the first has ended by then.
        var (tab, browser) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var token = TestContext.Current.CancellationToken;
        await using var connection = new Npgsql.NpgsqlConnection(accounts.System.AdminConnectionString);
        await connection.OpenAsync(token);
        await using (var transaction = await connection.BeginTransactionAsync(token))
        {
            await using var command = new Npgsql.NpgsqlCommand(
                $"SELECT 1 FROM identity.sessions WHERE id = '{tab.SessionId}' FOR UPDATE", connection, transaction);
            await command.ExecuteNonQueryAsync(token);
            using var client = new CancellationTokenSource();
            var request = accounts.PostSessionAsync("logout", browser.Cookie, tab.AccessToken, cancellation: client.Token);
            await EventSystem.EventuallyAsync(
                async () => await accounts.QueryAsync<bool>(
                    "SELECT EXISTS (SELECT FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database())"),
                "the sign-out waits for the second session");
            await client.CancelAsync();
            await Task.WhenAny(request);
            await Task.Delay(500, token); // Until the server has noticed.
            await transaction.CommitAsync(token);
        }

        await EventSystem.EventuallyAsync(
            async () => await accounts.UseAsync(tab.AccessToken) == HttpStatusCode.Unauthorized
                && await accounts.UseAsync(browser.AccessToken) == HttpStatusCode.Unauthorized,
            "both access tokens are refused");
    }

    [Fact]
    public async Task Given_no_session_any_more_the_answer_is_the_same_and_nothing_is_written()
    {
        var session = await accounts.SignInNewAsync();
        using var first = await accounts.PostSessionAsync("logout", session.Cookie, session.AccessToken);

        using var again = await accounts.PostSessionAsync("logout", session.Cookie, session.AccessToken);
        using var nobody = await accounts.PostSessionAsync("logout", cookie: null);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, nobody.StatusCode);
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.session.revoked' AND target_id = '{session.SessionId}'"));
    }

    [Fact]
    public async Task Given_an_old_token_is_recorded_as_reuse()
    {
        var session = await accounts.SignInNewAsync();
        await AgeAsync(300);
        using var refreshed = await accounts.PostSessionAsync("refresh", session.Cookie);
        await AgeAsync(11);

        using var response = await accounts.PostSessionAsync("logout", session.Cookie);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("reuse_detected", await accounts.QueryAsync<string>(
            $"SELECT revoke_reason FROM identity.sessions WHERE id = '{session.SessionId}'"));

        Task AgeAsync(int seconds) => accounts.System.ExecuteAsync(
            $"UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '{seconds} seconds' WHERE id = '{session.SessionId}'");
    }

    [Fact]
    public async Task Without_Valkey_ended_sessions_are_still_refused_and_the_others_go_on()
    {
        // Nothing listens on port 1.
        var api = accounts.Start("api", ("Redis:Configuration", "127.0.0.1:1,connectTimeout=200"));
        var (active, ended) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());

        using var response = await accounts.PostSessionAsync("logout", ended.Cookie, api: api);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(active.AccessToken, api));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(ended.AccessToken, api));
    }

    [Fact]
    public async Task Emails_passwords_and_tokens_are_in_no_log_trace_audit_entry_or_event()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var wrong = $"wrong {Cluster.NewId()}";
        using var failed = await accounts.SignInAsync(email, wrong);
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '1 minute' WHERE id = '{session.SessionId}'");
        var next = await TestSession.ReadAsync(await accounts.PostSessionAsync("refresh", session.Cookie));
        await accounts.UseAsync(next.AccessToken);
        await accounts.UseAsync(next.AccessToken + "x");
        using var signedOut = await accounts.PostSessionAsync("logout", next.Cookie, next.AccessToken);
        await accounts.UseAsync(next.AccessToken);

        string[] forbidden =
        [
            email, email.Split('@')[0], wrong, AccountSystem.Password, session.Cookie, next.Cookie,
            session.AccessToken, next.AccessToken, next.AccessToken.Split('.')[2],
        ];
        Assert.All(forbidden, secret => Assert.DoesNotContain(
            accounts.Logs.Entries, entry => entry.Contains(secret, StringComparison.OrdinalIgnoreCase)));
        var stored = await accounts.QueryAsync<string>(
            """
            SELECT (SELECT string_agg(payload::text, ' ') FROM platform.outbox_events)
                || (SELECT string_agg(a::text, ' ') FROM platform.audit_logs a)
            """);
        Assert.All(forbidden, secret => Assert.DoesNotContain(secret, stored!, StringComparison.OrdinalIgnoreCase));
    }
}
