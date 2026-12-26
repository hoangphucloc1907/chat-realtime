using System.Diagnostics;
using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>FR-008 and QS-014: signing out another device, or all of them, also with requests at the same moment.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR008_RemoteSignOut(AccountSystem accounts, ITestOutputHelper output)
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Given_another_session_ends_it_at_once_on_rest_and_closes_its_connection_with_4003()
    {
        await using var gateway = accounts.Start("gateway");
        var (here, elsewhere, _) = await SignInTwiceAsync();
        await using var ends = await accounts.ConnectAsync(gateway, elsewhere);
        await using var stays = await accounts.ConnectAsync(gateway, here);
        var closed = ends.WaitForCloseAsync();
        var watch = Stopwatch.StartNew();

        using var response = await EndAsync(here, elsewhere.SessionId);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await accounts.AssertEndedAsync(elsewhere, "remote_logout");
        output.WriteLine($"Remote sign-out to 401 on REST: at most {watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
        Assert.Equal(4003, await closed);
        output.WriteLine($"Remote sign-out to 4003: {watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(here.AccessToken));
        Assert.Empty(await stays.DrainAsync());
        // The owner did it, and the session that ended is the target.
        Assert.Equal($"user|{here.UserId}|{here.UserId}|remote_logout", await accounts.QueryAsync<string>(
            $"SELECT concat_ws('|', actor_type, actor_id, metadata->>'user_id', metadata->>'reason') FROM platform.audit_logs WHERE action = 'auth.session.revoked' AND target_id = '{elsewhere.SessionId}'"));
    }

    [Fact]
    public async Task A_session_of_somebody_else_answers_like_one_that_does_not_exist()
    {
        var (here, stranger) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());

        using var foreign = await EndAsync(here, stranger.SessionId);
        using var invented = await EndAsync(here, Cluster.NewId());

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, invented.StatusCode);
        Assert.Equal(await WithoutTraceAsync(invented), await WithoutTraceAsync(foreign));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(stranger.AccessToken));
        await TestSession.ReadAsync(await accounts.PostSessionAsync("refresh", stranger.Cookie), stranger.Cookie);

        static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var fields = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
            fields.Remove("trace_id");
            fields.Remove("instance"); // The path of the request.
            return fields.ToJsonString();
        }
    }

    [Fact]
    public async Task Ending_a_session_twice_is_harmless_and_is_written_once()
    {
        var (here, elsewhere, _) = await SignInTwiceAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => EndAsync(here, elsewhere.SessionId)));
        using var again = await EndAsync(here, elsewhere.SessionId);
        using var all = await EndOthersAsync(here);
        using var allAgain = await EndOthersAsync(here);

        Assert.All([.. answers, again, all, allAgain], answer => Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode));
        await accounts.AssertEndedAsync(elsewhere, "remote_logout");
        Assert.Equal(1, await AuditsAsync(elsewhere));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(here.AccessToken));
    }

    [Fact]
    public async Task Ending_it_again_repairs_a_list_that_has_missed_it()
    {
        var (here, elsewhere, _) = await SignInTwiceAsync();
        using var first = await EndAsync(here, elsewhere.SessionId);
        await EventSystem.EventuallyAsync(
            async () => await accounts.QueryAsync<long>(
                $"SELECT count(*) FROM platform.outbox_events e JOIN platform.processed_events p ON p.event_id = e.id WHERE e.aggregate_id = '{elsewhere.SessionId}' AND p.consumer = 'realtime-control'") == 1,
            "the worker has written it, too");
        await using var valkey = await accounts.Valkey.ConnectAsync();
        var key = $"auth:revoked:{elsewhere.SessionId}";
        Assert.True(await valkey.GetDatabase().KeyDeleteAsync(key));

        using var again = await EndAsync(here, elsewhere.SessionId);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.True(await valkey.GetDatabase().KeyExistsAsync(key));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(elsewhere.AccessToken));
    }

    [Fact]
    public async Task A_session_that_asks_too_often_does_not_keep_the_owner_out()
    {
        var api = accounts.Start("api", ("RateLimits:ManageSessionsPerSession:Permits", "2"));
        var (owner, thief, _) = await SignInTwiceAsync();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var allowed = await accounts.SessionListAsync(HttpMethod.Get, thief.AccessToken, api: api);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var list = await accounts.SessionListAsync(HttpMethod.Get, thief.AccessToken, api: api);
        using var one = await accounts.SessionListAsync(HttpMethod.Delete, thief.AccessToken, $"/{owner.SessionId}", api);
        using var others = await accounts.SessionListAsync(HttpMethod.Post, thief.AccessToken, "/revoke-others", api);
        using var byOwner = await accounts.SessionListAsync(HttpMethod.Post, owner.AccessToken, "/revoke-others", api);

        Assert.All([list, one, others], response => Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode));
        Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);
        await accounts.AssertEndedAsync(thief, "remote_logout");
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(owner.AccessToken));
    }

    [Fact]
    public async Task The_current_session_can_be_ended_too_and_then_decides_nothing_any_more()
    {
        var (here, elsewhere, _) = await SignInTwiceAsync();

        using var response = await EndAsync(here, here.SessionId);
        using var late = await EndOthersAsync(here);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await accounts.AssertEndedAsync(here, "remote_logout");
        Assert.Equal(HttpStatusCode.Unauthorized, late.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(elsewhere.AccessToken));
    }

    [Fact]
    public async Task All_others_end_and_neither_the_current_one_nor_other_people_do()
    {
        var (here, phone, email) = await SignInTwiceAsync();
        var laptop = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var stranger = await accounts.SignInNewAsync();

        using var response = await EndOthersAsync(here);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await accounts.AssertEndedAsync(phone, "remote_logout");
        await accounts.AssertEndedAsync(laptop, "remote_logout");
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(here.AccessToken));
        await TestSession.ReadAsync(await accounts.PostSessionAsync("refresh", here.Cookie), here.Cookie);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(stranger.AccessToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_sign_in_at_the_same_moment_is_ended_or_comes_afterwards(bool isSignInFirst)
    {
        var (here, _, email) = await SignInTwiceAsync();
        Func<Task<HttpResponseMessage>> signIn = () => accounts.SignInAsync(email);
        Func<Task<HttpResponseMessage>> endOthers = () => EndOthersAsync(here);

        var (first, second) = await accounts.InOrderAsync(
            $"SELECT 1 FROM identity.users WHERE id = '{here.UserId}' FOR UPDATE",
            isSignInFirst ? signIn : endOthers,
            isSignInFirst ? endOthers : signIn);

        var (signedIn, ended) = isSignInFirst ? (first, second) : (second, first);
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        var newSession = await TestSession.ReadAsync(signedIn);
        if (isSignInFirst)
        {
            await accounts.AssertEndedAsync(newSession, "remote_logout");
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(newSession.AccessToken));
        }

        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(here.AccessToken));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_refresh_at_the_same_moment_does_not_save_the_session(bool isRefreshFirst)
    {
        var (here, elsewhere, _) = await SignInTwiceAsync();
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '5 minutes' WHERE id = '{elsewhere.SessionId}'");
        Func<Task<HttpResponseMessage>> refresh = () => accounts.PostSessionAsync("refresh", elsewhere.Cookie);
        Func<Task<HttpResponseMessage>> endOthers = () => EndOthersAsync(here);

        var (first, second) = await accounts.InOrderAsync(
            $"SELECT 1 FROM identity.sessions WHERE id = '{elsewhere.SessionId}' FOR UPDATE",
            isRefreshFirst ? refresh : endOthers,
            isRefreshFirst ? endOthers : refresh);

        var (refreshed, ended) = isRefreshFirst ? (first, second) : (second, first);
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        if (isRefreshFirst)
        {
            // It got new tokens a moment before; they are worth nothing either.
            await accounts.AssertEndedAsync(await TestSession.ReadAsync(refreshed), "remote_logout");
        }
        else
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refreshed.StatusCode);
        }

        await accounts.AssertEndedAsync(elsewhere, "remote_logout");
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(here.AccessToken));
    }

    [Fact]
    public async Task Two_devices_that_end_each_other_leave_exactly_one()
    {
        var (one, two, _) = await SignInTwiceAsync();

        var (first, second) = await accounts.InOrderAsync(
            $"SELECT 1 FROM identity.users WHERE id = '{one.UserId}' FOR UPDATE",
            () => EndOthersAsync(one),
            () => EndOthersAsync(two));

        // The second request was signed in when it arrived, but not any more when its turn came.
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(one.AccessToken));
        await accounts.AssertEndedAsync(two, "remote_logout");
    }

    [Fact]
    public async Task Ended_while_Valkey_was_away_the_session_stays_refused_and_its_connection_closes()
    {
        await using var gateway = accounts.Start("gateway");
        var (here, elsewhere, _) = await SignInTwiceAsync();
        await using var client = await accounts.ConnectAsync(gateway, elsewhere);
        var closed = client.WaitForCloseAsync(TimeSpan.FromSeconds(60));

        await accounts.Valkey.KillAsync();
        using var response = await EndAsync(here, elsewhere.SessionId);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(elsewhere.AccessToken));

        await accounts.Valkey.StartAgainAsync();
        var watch = Stopwatch.StartNew();
        Assert.Equal(4003, await closed);
        output.WriteLine($"Valkey back to 4003: {watch.ElapsedMilliseconds} ms");
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(elsewhere.AccessToken));
        await EventSystem.EventuallyAsync(
            async () => await accounts.UseAsync(here.AccessToken) == HttpStatusCode.OK, "the current session goes on");
    }

    [Fact]
    public async Task No_token_is_in_an_audit_entry_event_or_log()
    {
        var (here, elsewhere, _) = await SignInTwiceAsync();
        using var one = await EndAsync(here, elsewhere.SessionId);
        using var others = await EndOthersAsync(here);
        using var list = await accounts.SessionListAsync(HttpMethod.Get, here.AccessToken);

        string[] forbidden =
        [
            here.Cookie, elsewhere.Cookie, here.AccessToken, elsewhere.AccessToken, elsewhere.AccessToken.Split('.')[2],
        ];
        var stored = await accounts.QueryAsync<string>(
            """
            SELECT (SELECT string_agg(payload::text, ' ') FROM platform.outbox_events)
                || (SELECT string_agg(a::text, ' ') FROM platform.audit_logs a)
            """);
        Assert.All(forbidden, secret =>
        {
            Assert.DoesNotContain(secret, stored!, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(accounts.Logs.Entries, entry => entry.Contains(secret, StringComparison.OrdinalIgnoreCase));
        });
    }

    private async Task<(TestSession Here, TestSession Elsewhere, string Email)> SignInTwiceAsync()
    {
        var email = await accounts.RegisterVerifiedAsync();
        return (
            await TestSession.ReadAsync(await accounts.SignInAsync(email)),
            await TestSession.ReadAsync(await accounts.SignInAsync(email)),
            email);
    }

    private Task<HttpResponseMessage> EndAsync(TestSession caller, Guid session) =>
        accounts.SessionListAsync(HttpMethod.Delete, caller.AccessToken, $"/{session}");

    private Task<HttpResponseMessage> EndOthersAsync(TestSession caller) =>
        accounts.SessionListAsync(HttpMethod.Post, caller.AccessToken, "/revoke-others");

    private Task<long> AuditsAsync(TestSession session) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.session.revoked' AND target_id = '{session.SessionId}'");
}
