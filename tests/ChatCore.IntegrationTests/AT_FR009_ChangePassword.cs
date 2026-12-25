using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>FR-009: whoever is signed in and knows the current password changes it.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR009_ChangePassword(AccountSystem accounts)
{
    private const string NewPassword = "a new and better password";
    private const string WrongPassword = "this is the wrong password";

    [Theory]
    [InlineData(null)] // On by default.
    [InlineData(true)]
    [InlineData(false)]
    public async Task Given_the_current_password_changes_it_and_ends_the_other_sessions_if_asked(bool? revokeOthers)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var here = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var elsewhere = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var stranger = await accounts.SignInNewAsync();

        using var response = await accounts.ChangeAsync(here, AccountSystem.Password, NewPassword, revokeOthers);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(here.AccessToken));
        await TestSession.ReadAsync(await accounts.PostSessionAsync("refresh", here.Cookie), here.Cookie);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(stranger.AccessToken));
        if (revokeOthers is false)
        {
            Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(elsewhere.AccessToken));
        }
        else
        {
            await accounts.AssertEndedAsync(elsewhere, "password_changed");
        }

        await accounts.AssertPasswordAsync(email, NewPassword, AccountSystem.Password);
        Assert.Equal(1, await accounts.QueryAsync<long>(
            $"SELECT count(*) FROM platform.audit_logs WHERE action = 'auth.password.changed' AND actor_id = '{here.UserId}' AND target_id = '{here.UserId}'"));
        Assert.Equal("Your chat-core password was changed", (await accounts.MailsAsync(email, 2))[0].Subject);
    }

    [Fact]
    public async Task Given_a_link_for_a_reset_from_before_it_no_longer_works()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var token = await accounts.RequestResetAsync(email);
        using var changed = await accounts.ChangeAsync(session, AccountSystem.Password, NewPassword);

        using var reset = await accounts.ResetAsync(token, "the password of somebody else");

        Assert.Equal(HttpStatusCode.Gone, reset.StatusCode);
    }

    [Fact]
    public async Task Given_wrong_passwords_changes_nothing_and_limits_them_apart_from_the_changes()
    {
        var api = accounts.Start(
            "api", ("RateLimits:WrongPasswordPerUser:Permits", "2"), ("RateLimits:WrongPasswordPerUser:Seconds", "86400"));
        var session = await accounts.SignInNewAsync();
        var current = AccountSystem.Password;
        for (var round = 0; round < 3; round++)
        {
            var next = $"{NewPassword} {round}";
            using var rejected = await accounts.ChangeAsync(session, current, "too short", api: api);
            using var changed = await accounts.ChangeAsync(session, current, next, api: api);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
            current = next;
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var wrong = await accounts.ChangeAsync(session, WrongPassword, NewPassword, api: api);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal("auth.invalid_credentials",
                (await FLOW_F02_SendAcrossGateways.ReadAsync(wrong)).GetProperty("code").GetString());
        }

        using var limited = await accounts.ChangeAsync(session, current, NewPassword, api: api);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken));
    }

    [Fact]
    public async Task Given_too_many_changes_with_the_right_password_returns_429()
    {
        // Each costs two password hashes, an event and an e-mail.
        var api = accounts.Start(
            "api", ("RateLimits:ChangePasswordPerUser:Permits", "2"), ("RateLimits:ChangePasswordPerUser:Seconds", "86400"));
        var session = await accounts.SignInNewAsync();
        using var first = await accounts.ChangeAsync(session, AccountSystem.Password, NewPassword, api: api);
        using var second = await accounts.ChangeAsync(session, NewPassword, AccountSystem.Password, api: api);

        using var third = await accounts.ChangeAsync(session, AccountSystem.Password, NewPassword, api: api);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
    }

    [Fact]
    public async Task Given_a_breached_password_refuses_it()
    {
        var session = await accounts.SignInNewAsync();

        using var response = await accounts.ChangeAsync(session, AccountSystem.Password, BreachService.BreachedPassword);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Given_nobody_or_a_session_that_has_ended_is_refused()
    {
        var session = await accounts.SignInNewAsync();
        using var signedOut = await accounts.PostSessionAsync("logout", session.Cookie, session.AccessToken);

        using var ended = await accounts.ChangeAsync(session, AccountSystem.Password, NewPassword);
        using var nobody = await accounts.PostAsync(
            "/v1/auth/password/change", new { current_password = AccountSystem.Password, new_password = NewPassword });

        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
    }

    [Theory]
    [InlineData("current_password")]
    [InlineData("new_password")]
    public async Task Given_a_missing_field_names_it(string missing)
    {
        var session = await accounts.SignInNewAsync();

        using var response = await accounts.ChangeAsync(
            session,
            missing == "current_password" ? null : AccountSystem.Password,
            missing == "new_password" ? null : NewPassword);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal("/" + missing, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    [Fact]
    public async Task Given_the_flag_is_off_the_password_stays()
    {
        var api = accounts.Start("api", ("Features:accounts.password_change", "false"));

        using var response = await accounts.ChangeAsync(
            await accounts.SignInNewAsync(), AccountSystem.Password, NewPassword, api: api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
