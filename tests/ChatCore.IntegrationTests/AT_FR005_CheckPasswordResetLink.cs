using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>FR-005, OQ-037: the page behind the link learns when it is opened whether the link still works.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR005_CheckPasswordResetLink(AccountSystem accounts)
{
    private const string Route = "/v1/auth/password/reset/check";
    private const string NewPassword = "a new and better password";
    private const string Limit = "check_password_reset_link_per_address";

    [Fact]
    public async Task Given_a_valid_link_says_so_and_does_not_use_the_link_up()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);

        for (var time = 0; time < 2; time++)
        {
            using var check = await CheckAsync(token);
            Assert.Equal(HttpStatusCode.NoContent, check.StatusCode);
        }

        await accounts.AssertPasswordAsync(email, AccountSystem.Password, NewPassword);
        using var reset = await accounts.ResetAsync(token, NewPassword);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
    }

    [Fact]
    public async Task Given_a_used_link_answers_like_the_reset()
    {
        var token = await accounts.RequestResetAsync(await accounts.RegisterVerifiedAsync());
        using var reset = await accounts.ResetAsync(token, NewPassword);

        using var check = await CheckAsync(token);
        using var again = await accounts.ResetAsync(token, NewPassword);

        Assert.Equal(HttpStatusCode.Gone, check.StatusCode);
        Assert.Equal(again.StatusCode, check.StatusCode);
        Assert.Equal(await CodeAsync(again), await CodeAsync(check));
    }

    [Theory]
    [InlineData("UPDATE identity.verification_tokens SET expires_at = now() - interval '1 second' WHERE purpose = 'password_reset' AND user_id = '{0}'")]
    [InlineData("UPDATE identity.users SET status = 'locked' WHERE id = '{0}'")]
    public async Task Given_an_expired_link_or_a_suspended_account_returns_410(string change)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var token = await accounts.RequestResetAsync(email);
        await accounts.System.ExecuteAsync(
            change.Replace("{0}", $"{await accounts.UserIdAsync(email)}", StringComparison.Ordinal));

        using var check = await CheckAsync(token);

        Assert.Equal(HttpStatusCode.Gone, check.StatusCode);
    }

    [Fact]
    public async Task Given_the_link_of_a_registration_returns_410()
    {
        var (_, token) = await accounts.RegisterNewAsync();

        using var check = await CheckAsync(token);

        Assert.Equal(HttpStatusCode.Gone, check.StatusCode);
    }

    public static TheoryData<string?, HttpStatusCode, string> NoTokens => new()
    {
        { "unknown", HttpStatusCode.Gone, "password_reset.invalid_link" },
        { "không phải token", HttpStatusCode.Gone, "password_reset.invalid_link" },
        { "", HttpStatusCode.BadRequest, "validation_error" },
        { null, HttpStatusCode.BadRequest, "validation_error" },
        { new string('x', 129), HttpStatusCode.BadRequest, "validation_error" },
    };

    [Theory]
    [MemberData(nameof(NoTokens))]
    public async Task Given_no_real_token_is_refused(string? token, HttpStatusCode status, string code)
    {
        using var check = await CheckAsync(token);

        Assert.Equal(status, check.StatusCode);
        Assert.Equal(code, await CodeAsync(check));
    }

    [Fact]
    public async Task Checking_uses_up_no_attempt_to_reset()
    {
        var api = accounts.Start(
            "api",
            ("RateLimits:ResetPasswordPerUser:Permits", "1"),
            ("RateLimits:ResetPasswordPerUser:Seconds", "86400"));
        var token = await accounts.RequestResetAsync(await accounts.RegisterVerifiedAsync());
        using var first = await CheckAsync(token, api);
        using var second = await CheckAsync(token, api);

        using var reset = await accounts.ResetAsync(token, NewPassword, api: api);

        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
    }

    [Fact]
    public async Task Given_too_many_checks_from_one_address_returns_429_and_the_link_still_works()
    {
        var api = accounts.Start(
            "api",
            ("RateLimits:CheckPasswordResetLinkPerAddress:Permits", "1"),
            ("RateLimits:CheckPasswordResetLinkPerAddress:Seconds", "86400"));
        var token = await accounts.RequestResetAsync(await accounts.RegisterVerifiedAsync());
        await accounts.ClearAddressLimitAsync(Limit);
        try
        {
            using var used = await CheckAsync("unknown", api);
            using var limited = await CheckAsync(token, api);
            using var reset = await accounts.ResetAsync(token, NewPassword, api: api);

            Assert.Equal(HttpStatusCode.Gone, used.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        }
        finally
        {
            await accounts.ClearAddressLimitAsync(Limit);
        }
    }

    [Fact]
    public async Task Token_is_not_logged()
    {
        var token = await accounts.RequestResetAsync(await accounts.RegisterVerifiedAsync());
        using var check = await CheckAsync(token);

        Assert.Equal(HttpStatusCode.NoContent, check.StatusCode);
        Assert.DoesNotContain(accounts.Logs.Entries, entry => entry.Contains(token, StringComparison.Ordinal));
    }

    private Task<HttpResponseMessage> CheckAsync(string? token, RoleHost? api = null) =>
        accounts.PostAsync(Route, new { token }, api: api);

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString();
}
