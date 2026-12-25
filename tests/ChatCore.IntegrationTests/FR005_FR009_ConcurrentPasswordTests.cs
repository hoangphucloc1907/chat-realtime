using System.Net;
using Npgsql;

namespace ChatCore.IntegrationTests;

/// <summary>
/// FR-005, FR-009 with requests at the same time against PostgreSQL. Two kinds of test: many requests at once, and two
/// requests in a known order, because the first of them is held at a row that the test has locked. PostgreSQL gives a row
/// to those who wait in the order of their arrival.
/// </summary>
[Collection(nameof(AccountTests))]
public sealed class FR005_FR009_ConcurrentPasswordTests(AccountSystem accounts)
{
    private const string NewPassword = "a new and better password";

    [Fact]
    public async Task One_token_many_times_at_once_sets_one_password()
    {
        await using var second = accounts.Start("api"); // Two processes.
        for (var round = 0; round < 3; round++)
        {
            var email = await accounts.RegisterVerifiedAsync();
            var token = await accounts.RequestResetAsync(email);

            var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(index =>
                accounts.ResetAsync(token, PasswordOf(index), api: index % 2 == 0 ? accounts.Api : second)));

            var winner = Assert.Single(Enumerable.Range(0, 10), index => responses[index].StatusCode == HttpStatusCode.NoContent);
            Assert.Equal(9, responses.Count(response => response.StatusCode == HttpStatusCode.Gone));
            await accounts.AssertPasswordAsync(email, PasswordOf(winner), PasswordOf((winner + 1) % 10));
            Assert.Equal(1, await CountAuditAsync("auth.password.reset", await accounts.UserIdAsync(email)));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sign_in_with_the_old_password_during_a_reset_leaves_no_session(bool isResetFirst)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var user = await accounts.UserIdAsync(email);
        var token = await accounts.RequestResetAsync(email);

        var (reset, signIn) = await InOrderAsync(
            $"SELECT 1 FROM identity.users WHERE id = '{user}' FOR UPDATE",
            () => accounts.ResetAsync(token, NewPassword),
            () => accounts.SignInAsync(email),
            isResetFirst);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        if (isResetFirst)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, signIn.StatusCode);
        }
        else
        {
            await accounts.AssertEndedAsync(await TestSession.ReadAsync(signIn), "password_changed");
        }

        Assert.Equal(0, await CountActiveAsync(user));
        await accounts.AssertPasswordAsync(email, NewPassword, AccountSystem.Password);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refresh_during_a_reset_does_not_save_the_session(bool isResetFirst)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await AgeAsync(session.UserId);
        var token = await accounts.RequestResetAsync(email);

        var (reset, refresh) = await InOrderAsync(
            $"SELECT 1 FROM identity.sessions WHERE id = '{session.SessionId}' FOR UPDATE",
            () => accounts.ResetAsync(token, NewPassword),
            () => accounts.PostSessionAsync("refresh", session.Cookie),
            isResetFirst);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        if (isResetFirst)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        }
        else
        {
            var refreshed = await TestSession.ReadAsync(refresh);
            Assert.NotEqual(session.Cookie, refreshed.Cookie);
            await accounts.AssertEndedAsync(refreshed, "password_changed");
        }

        await accounts.AssertEndedAsync(session, "password_changed");
    }

    [Fact]
    public async Task Reset_among_many_sign_ins_and_refreshes_ends_every_session()
    {
        for (var round = 0; round < 5; round++)
        {
            var email = await accounts.RegisterVerifiedAsync();
            var user = await accounts.UserIdAsync(email);
            var sessions = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
                await TestSession.ReadAsync(await accounts.SignInAsync(email))));
            await AgeAsync(user);
            var token = await accounts.RequestResetAsync(email);

            var signIns = Task.WhenAll(Enumerable.Range(0, 4).Select(_ => accounts.SignInAsync(email)));
            var refreshes = Task.WhenAll(sessions.Select(session => accounts.PostSessionAsync("refresh", session.Cookie)));
            using var reset = await accounts.ResetAsync(token, NewPassword);

            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
            var answers = (await signIns).Concat(await refreshes).ToArray();
            Assert.Equal(0, await CountActiveAsync(user));
            foreach (var answer in answers.Where(answer => answer.StatusCode == HttpStatusCode.OK))
            {
                await accounts.AssertEndedAsync(await TestSession.ReadAsync(answer), "password_changed");
            }

            Assert.All(answers, answer => Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized }));
        }

        await accounts.ClearAddressLimitAsync("sign_in_per_address");
    }

    [Fact]
    public async Task Many_changes_at_once_with_the_same_current_password_change_it_once()
    {
        for (var round = 0; round < 3; round++)
        {
            var email = await accounts.RegisterVerifiedAsync();
            var sessions = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
                await TestSession.ReadAsync(await accounts.SignInAsync(email))));

            // Each from a session of its own, and without ending the others: only the password decides.
            var responses = await Task.WhenAll(sessions.Select((session, index) =>
                accounts.ChangeAsync(session, AccountSystem.Password, PasswordOf(index), revokeOthers: false)));

            var winner = Assert.Single(Enumerable.Range(0, 8), index => responses[index].StatusCode == HttpStatusCode.NoContent);
            Assert.Equal(7, responses.Count(response => response.StatusCode == HttpStatusCode.Unauthorized));
            await accounts.AssertPasswordAsync(email, PasswordOf(winner), PasswordOf((winner + 1) % 8));
            Assert.Equal(1, await CountAuditAsync("auth.password.changed", sessions[0].UserId));
        }
    }

    [Fact]
    public async Task Two_changes_that_end_the_other_sessions_leave_only_that_of_the_winner()
    {
        for (var round = 0; round < 5; round++)
        {
            var email = await accounts.RegisterVerifiedAsync();
            var first = await TestSession.ReadAsync(await accounts.SignInAsync(email));
            var second = await TestSession.ReadAsync(await accounts.SignInAsync(email));

            var responses = await Task.WhenAll(
                accounts.ChangeAsync(first, AccountSystem.Password, PasswordOf(0)),
                accounts.ChangeAsync(second, AccountSystem.Password, PasswordOf(1)));

            var isFirst = responses[0].StatusCode == HttpStatusCode.NoContent;
            Assert.Equal(HttpStatusCode.Unauthorized, responses[isFirst ? 1 : 0].StatusCode);
            Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync((isFirst ? first : second).AccessToken));
            await accounts.AssertEndedAsync(isFirst ? second : first, "password_changed");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reset_beats_a_change_at_the_same_time(bool isResetFirst)
    {
        // Somebody in a stolen session, who knows the old password, must not get the last word.
        var email = await accounts.RegisterVerifiedAsync();
        var thief = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var token = await accounts.RequestResetAsync(email);

        var (reset, change) = await InOrderAsync(
            $"SELECT 1 FROM identity.users WHERE id = '{thief.UserId}' FOR UPDATE",
            () => accounts.ResetAsync(token, NewPassword),
            () => accounts.ChangeAsync(thief, AccountSystem.Password, "the password of the thief"),
            isResetFirst);

        // A change makes earlier links useless, so the owner asks for another one.
        Assert.Equal(isResetFirst ? HttpStatusCode.NoContent : HttpStatusCode.Gone, reset.StatusCode);
        Assert.Equal(isResetFirst ? HttpStatusCode.Unauthorized : HttpStatusCode.NoContent, change.StatusCode);
        if (!isResetFirst)
        {
            using var again = await accounts.ResetAsync(await accounts.RequestResetAsync(email), NewPassword);
            Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        }

        await accounts.AssertEndedAsync(thief, "password_changed");
        await accounts.AssertPasswordAsync(email, NewPassword, "the password of the thief");
    }

    [Fact]
    public async Task Sign_out_of_the_session_while_its_change_waits_stops_the_change()
    {
        // The access token was still good when the request began. Whoever has signed out must not find another password.
        var email = await accounts.RegisterVerifiedAsync();
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var token = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(accounts.System.AdminConnectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = new NpgsqlCommand(
            $"SELECT 1 FROM identity.users WHERE id = '{session.UserId}' FOR UPDATE", connection, transaction);
        await command.ExecuteNonQueryAsync(token);
        var waiting = accounts.ChangeAsync(session, AccountSystem.Password, NewPassword);
        await WaitingAsync(1);

        // Locks only the session, so it does not wait for the account.
        using var signedOut = await accounts.PostSessionAsync("logout", session.Cookie, session.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        Assert.False(waiting.IsCompleted);
        await transaction.CommitAsync(token);
        using var change = await waiting;

        Assert.Equal(HttpStatusCode.Unauthorized, change.StatusCode);
        await accounts.AssertPasswordAsync(email, AccountSystem.Password, NewPassword);
        Assert.Equal(0, await CountAuditAsync("auth.password.changed", session.UserId));
        // The password was right, so this is no failed attempt either.
        Assert.Equal(0, await CountAuditAsync("auth.password.change_failed", session.UserId));
        Assert.Equal(0, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{session.UserId}' AND type = 'chatcore.identity.user.password_changed.v1'"));
    }

    private static string PasswordOf(int index) => $"{NewPassword} {index}";

    private Task<long> CountActiveAsync(Guid user) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM identity.sessions WHERE user_id = '{user}' AND revoked_at IS NULL");

    private Task<long> CountAuditAsync(string action, Guid user) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM platform.audit_logs WHERE action = '{action}' AND target_id = '{user}'");

    /// <summary>A refresh replaces a token only when it is not brand new (ADR-0030).</summary>
    private Task AgeAsync(Guid user) => accounts.System.ExecuteAsync(
        $"UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '5 minutes' WHERE user_id = '{user}'");

    private async Task<(HttpResponseMessage Reset, HttpResponseMessage Other)> InOrderAsync(
        string rowLock, Func<Task<HttpResponseMessage>> reset, Func<Task<HttpResponseMessage>> other, bool isResetFirst)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(accounts.System.AdminConnectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var command = new NpgsqlCommand(rowLock, connection, transaction);
        await command.ExecuteNonQueryAsync(token);

        var first = isResetFirst ? reset() : other();
        await WaitingAsync(1);
        var second = isResetFirst ? other() : reset();
        await WaitingAsync(2);
        await transaction.CommitAsync(token);
        return isResetFirst ? (await first, await second) : (await second, await first);
    }

    private Task WaitingAsync(int count) => EventSystem.EventuallyAsync(
        async () => await accounts.QueryAsync<long>(
            "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()") == count,
        $"{count} requests wait for the row");
}
