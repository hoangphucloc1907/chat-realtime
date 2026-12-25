using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>FR-007: the owner sees the devices that are signed in. The approximate location is OQ-036.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR007_SessionList(AccountSystem accounts)
{
    [Fact]
    public async Task Shows_every_active_session_with_the_current_one_first_and_then_the_last_used()
    {
        var email = await accounts.RegisterVerifiedAsync();
        var oldest = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var here = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var newest = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await accounts.SignInNewAsync(); // Somebody else.
        await accounts.System.ExecuteAsync(
            $"""
            UPDATE identity.sessions SET user_agent = 'Mozilla/5.0 <b>Test</b>', ip_last = '203.0.113.7' WHERE id = '{oldest.SessionId}';
            UPDATE identity.devices SET name = 'Điện thoại của Mẹ' WHERE id = '{oldest.DeviceId}'
            """);

        var items = await ReadAsync(here);

        Assert.Equal(
            [here.SessionId, newest.SessionId, oldest.SessionId], items.Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal([true, false, false], items.Select(item => item.GetProperty("current").GetBoolean()));
        Assert.Equal("Điện thoại của Mẹ", items[2].GetProperty("device_name").GetString());
        Assert.Equal("Mozilla/5.0 <b>Test</b>", items[2].GetProperty("user_agent").GetString());
        Assert.All(items, item =>
        {
            Assert.InRange(
                item.GetProperty("created_at").GetDateTimeOffset(), TimeProvider.System.GetUtcNow().AddMinutes(-5), TimeProvider.System.GetUtcNow().AddMinutes(1));
            Assert.True(item.GetProperty("last_seen_at").GetDateTimeOffset() >= item.GetProperty("created_at").GetDateTimeOffset());
        });
        // Neither an address nor anything else of the row goes out by accident.
        string[] known = ["id", "device_name", "user_agent", "created_at", "last_seen_at", "current"];
        Assert.All(items.SelectMany(item => item.EnumerateObject()), field => Assert.Contains(field.Name, known));
    }

    [Fact]
    public async Task A_refresh_moves_the_last_activity()
    {
        var session = await accounts.SignInNewAsync();
        await accounts.System.ExecuteAsync(
            $"""
            UPDATE identity.sessions SET refresh_issued_at = refresh_issued_at - interval '1 hour',
                   created_at = created_at - interval '1 hour', last_seen_at = last_seen_at - interval '1 hour'
             WHERE id = '{session.SessionId}'
            """);
        var before = Assert.Single(await ReadAsync(session)).GetProperty("last_seen_at").GetDateTimeOffset();

        var next = await TestSession.ReadAsync(await accounts.PostSessionAsync("refresh", session.Cookie));

        var after = Assert.Single(await ReadAsync(next)).GetProperty("last_seen_at").GetDateTimeOffset();
        Assert.InRange(after - before, TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(61));
    }

    [Theory]
    [InlineData("revoked_at = now(), revoke_reason = 'logout'")]
    [InlineData("idle_expires_at = now() - interval '1 second'")]
    [InlineData("absolute_expires_at = now() - interval '1 second'")]
    public async Task Sessions_that_have_ended_are_not_in_the_list(string change)
    {
        var email = await accounts.RegisterVerifiedAsync();
        var ended = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var here = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await accounts.System.ExecuteAsync($"UPDATE identity.sessions SET {change} WHERE id = '{ended.SessionId}'");

        Assert.Equal(here.SessionId, Assert.Single(await ReadAsync(here)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Without_a_session_there_is_no_list()
    {
        var session = await accounts.SignInNewAsync();
        using var signedOut = await accounts.PostSessionAsync("logout", session.Cookie);

        using var ended = await accounts.SessionListAsync(HttpMethod.Get, session.AccessToken);
        using var nobody = await accounts.SessionListAsync(HttpMethod.Get, accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
    }

    [Fact]
    public async Task Switched_off_the_endpoints_do_not_exist()
    {
        var api = accounts.Start("api", ("Features:accounts.sessions", "false"));
        var session = await accounts.SignInNewAsync();

        using var list = await accounts.SessionListAsync(HttpMethod.Get, session.AccessToken, api: api);
        using var one = await accounts.SessionListAsync(HttpMethod.Delete, session.AccessToken, $"/{session.SessionId}", api);
        using var others = await accounts.SessionListAsync(HttpMethod.Post, session.AccessToken, "/revoke-others", api);

        Assert.All([list, one, others], response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken));
    }

    private async Task<JsonElement[]> ReadAsync(TestSession session)
    {
        using var response = await accounts.SessionListAsync(HttpMethod.Get, session.AccessToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return [.. body.GetProperty("items").EnumerateArray()];
    }
}
