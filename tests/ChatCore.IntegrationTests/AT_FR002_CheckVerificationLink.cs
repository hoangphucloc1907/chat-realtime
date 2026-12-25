using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>FR-002, OQ-034: the page behind the link learns when it is opened whether the link still works.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR002_CheckVerificationLink(AccountSystem accounts)
{
    private const string Route = "/v1/auth/verify-email/check";

    [Fact]
    public async Task Given_a_valid_link_names_the_email_and_does_not_use_the_link_up()
    {
        var (email, token) = await accounts.RegisterNewAsync();

        for (var time = 0; time < 2; time++)
        {
            using var check = await CheckAsync(token);
            Assert.Equal(HttpStatusCode.OK, check.StatusCode);
            var body = await FLOW_F02_SendAcrossGateways.ReadAsync(check);
            Assert.Equal(email, body.GetProperty("email").GetString());
        }

        Assert.Equal("unverified", await accounts.StatusAsync(email));
        using var completed = await accounts.CompleteAsync(token);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    [Fact]
    public async Task Given_a_used_link_answers_like_verify_email()
    {
        var (_, token) = await accounts.RegisterNewAsync();
        using var completed = await accounts.CompleteAsync(token);

        using var check = await CheckAsync(token);
        using var again = await accounts.CompleteAsync(token);

        Assert.Equal(HttpStatusCode.Gone, check.StatusCode);
        Assert.Equal(again.StatusCode, check.StatusCode);
        Assert.Equal(await CodeAsync(again), await CodeAsync(check));
    }

    [Theory]
    [InlineData("expires_at = now() - interval '1 second'")]
    [InlineData("purpose = 'password_reset'")]
    public async Task Given_an_expired_link_or_one_for_another_purpose_returns_410(string change)
    {
        var (email, token) = await accounts.RegisterNewAsync();
        await accounts.System.ExecuteAsync(
            $"UPDATE identity.verification_tokens SET {change} WHERE user_id = '{await accounts.UserIdAsync(email)}'");

        using var check = await CheckAsync(token);

        Assert.Equal(HttpStatusCode.Gone, check.StatusCode);
    }

    public static TheoryData<string?, HttpStatusCode, string> NoTokens => new()
    {
        { "unknown", HttpStatusCode.Gone, "email_verification.invalid_link" },
        { "không phải token", HttpStatusCode.Gone, "email_verification.invalid_link" },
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
    public async Task Checking_uses_up_no_attempt_to_complete_the_account()
    {
        var api = accounts.Start(
            "api",
            ("RateLimits:CompleteRegistrationPerUser:Permits", "1"),
            ("RateLimits:CompleteRegistrationPerUser:Seconds", "86400"));
        var (_, token) = await accounts.RegisterNewAsync();
        using var first = await CheckAsync(token, api);
        using var second = await CheckAsync(token, api);

        using var completed = await accounts.CompleteAsync(token, api: api);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
    }

    [Fact]
    public async Task Given_too_many_checks_from_one_address_returns_429_and_the_link_still_works()
    {
        var api = accounts.Start(
            "api",
            ("RateLimits:CheckVerificationLinkPerAddress:Permits", "1"),
            ("RateLimits:CheckVerificationLinkPerAddress:Seconds", "86400"));
        var (_, token) = await accounts.RegisterNewAsync();
        await accounts.ClearAddressLimitAsync("check_verification_link_per_address");
        try
        {
            using var used = await CheckAsync("unknown", api);
            using var limited = await CheckAsync(token, api);
            using var completed = await accounts.CompleteAsync(token, api: api);

            Assert.Equal(HttpStatusCode.Gone, used.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
        }
        finally
        {
            await accounts.ClearAddressLimitAsync("check_verification_link_per_address");
        }
    }

    [Fact]
    public async Task Neither_token_nor_email_is_logged()
    {
        var (email, token) = await accounts.RegisterNewAsync();
        using var check = await CheckAsync(token);

        Assert.DoesNotContain(accounts.Logs.Entries, entry => entry.Contains(token, StringComparison.Ordinal));
        Assert.DoesNotContain(accounts.Logs.Entries, entry => entry.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    private Task<HttpResponseMessage> CheckAsync(string? token, RoleHost? api = null) =>
        accounts.PostAsync(Route, new { token }, api: api);

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString();
}
