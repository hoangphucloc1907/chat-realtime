using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>ADR-0013 §6, flow F01, TH-08, TH-13: the ticket opens one WebSocket, once, from the web client only.</summary>
[Collection(nameof(AccountTests))]
public sealed class SEC_TH13_RealtimeTickets(AccountSystem accounts)
{
    [Fact]
    public async Task Ticket_opens_a_connection_of_the_session_that_asked_for_it()
    {
        await using var gateway = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();

        using var response = await accounts.RequestTicketAsync(session.AccessToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("ws://localhost/rt/v1", body.GetProperty("url").GetString());
        var ticket = body.GetProperty("ticket").GetString()!;
        Assert.Equal(43, ticket.Length); // 256 random bits
        Assert.InRange(
            body.GetProperty("expires_at").GetDateTimeOffset() - TimeProvider.System.GetUtcNow(),
            TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));

        await using var client = await RealtimeClient.OpenAsync(gateway, ticket, AccountSystem.AppUrl);
        await client.SendAsync(
            "hello", new { client = new { name = "test", version = "1" }, capabilities = Array.Empty<string>() });
        var hello = await client.ReceiveAsync();
        Assert.Equal(session.SessionId, hello.GetProperty("data").GetProperty("session_id").GetGuid());
    }

    [Fact]
    public async Task Ticket_used_twice_at_the_same_moment_on_two_gateways_opens_exactly_one_connection()
    {
        await using var gateway1 = accounts.Start("gateway");
        await using var gateway2 = accounts.Start("gateway");
        var session = await accounts.SignInNewAsync();
        for (var round = 0; round < 15; round++)
        {
            var ticket = await accounts.TicketAsync(session.AccessToken);

            var clients = await Task.WhenAll(
                RealtimeClient.OpenAsync(gateway1, ticket, AccountSystem.AppUrl),
                RealtimeClient.OpenAsync(gateway2, ticket, AccountSystem.AppUrl));

            var results = await Task.WhenAll(clients.Select(FirstAnswerAsync));
            Assert.Equal(["4001", "hello_ok"], results.Order(StringComparer.Ordinal));
            foreach (var client in clients)
            {
                await client.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task Used_ticket_closes_with_4001()
    {
        await using var gateway = accounts.Start("gateway");
        var ticket = await accounts.TicketAsync((await accounts.SignInNewAsync()).AccessToken);
        await using var first = await RealtimeClient.ConnectAsync(gateway, ticket, AccountSystem.AppUrl);

        await using var second = await RealtimeClient.OpenAsync(gateway, ticket, AccountSystem.AppUrl);

        Assert.Equal(HttpStatusCode.SwitchingProtocols, second.HandshakeStatus);
        Assert.Equal(4001, await second.WaitForCloseAsync());
        Assert.Empty(await first.DrainAsync());
    }

    [Fact]
    public async Task Expired_ticket_closes_with_4001()
    {
        await using var gateway = accounts.Start("gateway");
        await using var valkey = await accounts.Valkey.ConnectAsync();
        var session = await accounts.SignInNewAsync();
        var before = await TicketKeysAsync(valkey);
        var ticket = await accounts.TicketAsync(session.AccessToken);
        var key = Assert.Single((await TicketKeysAsync(valkey)).Except(before));
        var lifetime = await valkey.GetDatabase().KeyTimeToLiveAsync(key);
        Assert.InRange(lifetime!.Value, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));

        // Valkey lets it expire, only sooner.
        await valkey.GetDatabase().KeyExpireAsync(key, TimeSpan.FromMilliseconds(1));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        await using var client = await RealtimeClient.OpenAsync(gateway, ticket, AccountSystem.AppUrl);

        Assert.Equal(4001, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Invented_ticket_closes_with_4001()
    {
        await using var gateway = accounts.Start("gateway");
        var invented = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        foreach (var ticket in new[] { invented, "", "x", new string('a', 5000), "*", "%0D%0A" })
        {
            await using var client = await RealtimeClient.OpenAsync(gateway, ticket, AccountSystem.AppUrl);
            Assert.Equal(4001, await client.WaitForCloseAsync());
        }
    }

    [Theory]
    [InlineData("http://evil.test")]
    [InlineData("https://app.test:18080")]
    [InlineData("http://app.test")]
    [InlineData("http://app.test:18080.evil.test")]
    [InlineData("null")]
    [InlineData(null)]
    public async Task Other_origin_is_refused_with_403_and_does_not_use_the_ticket_up(string? origin)
    {
        await using var gateway = accounts.Start("gateway");
        var ticket = await accounts.TicketAsync((await accounts.SignInNewAsync()).AccessToken);

        await using var refused = await RealtimeClient.OpenAsync(gateway, ticket, origin);

        Assert.Equal(HttpStatusCode.Forbidden, refused.HandshakeStatus);
        await using var accepted = await RealtimeClient.ConnectAsync(gateway, ticket, AccountSystem.AppUrl);
    }

    [Fact]
    public async Task Every_origin_of_the_allowlist_is_accepted()
    {
        await using var gateway = accounts.Start(
            "gateway", ("Gateway:AllowedOrigins", "https://one.test, http://two.test:81"));
        var session = await accounts.SignInNewAsync();

        foreach (var origin in new[] { "https://one.test", "http://two.test:81" })
        {
            await using var client = await RealtimeClient.ConnectAsync(
                gateway, await accounts.TicketAsync(session.AccessToken), origin);
        }
    }

    [Fact]
    public async Task Without_a_valid_session_there_is_no_ticket()
    {
        var session = await accounts.SignInNewAsync();
        using var signedOut = await accounts.PostSessionAsync("logout", session.Cookie);

        using var nobody = await accounts.RequestTicketAsync(null);
        using var ended = await accounts.RequestTicketAsync(session.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.StatusCode);
    }

    [Fact]
    public async Task Tickets_are_limited_per_session()
    {
        var api = accounts.Start("api", ("RateLimits:RealtimeTicketPerSession:Permits", "2"));
        var email = await accounts.RegisterVerifiedAsync();
        var here = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        var elsewhere = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await accounts.TicketAsync(here.AccessToken, api);
        await accounts.TicketAsync(here.AccessToken, api);

        using var refused = await accounts.RequestTicketAsync(here.AccessToken, api);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        await accounts.TicketAsync(elsewhere.AccessToken, api);
    }

    [Fact]
    public async Task Without_Valkey_the_client_learns_that_there_is_no_realtime_now()
    {
        // Nothing listens on port 1.
        var api = accounts.Start("api", ("Redis:Configuration", "127.0.0.1:1,connectTimeout=200"));
        var session = await accounts.SignInNewAsync();

        using var response = await accounts.RequestTicketAsync(session.AccessToken, api);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("realtime.unavailable", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_Valkey_the_gateway_closes_with_1011_so_that_the_client_waits_before_the_next_attempt()
    {
        await using var gateway = accounts.Start("gateway", ("Redis:Configuration", "127.0.0.1:1,connectTimeout=200"));
        var ticket = await accounts.TicketAsync((await accounts.SignInNewAsync()).AccessToken);

        await using var client = await RealtimeClient.OpenAsync(gateway, ticket, AccountSystem.AppUrl);

        Assert.Equal(1011, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Switched_off_there_are_no_tickets()
    {
        var api = accounts.Start("api", ("Features:realtime.tickets", "false"));

        using var response = await accounts.RequestTicketAsync((await accounts.SignInNewAsync()).AccessToken, api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Development_token_gets_a_real_ticket_although_it_has_no_session()
    {
        await using var gateway = accounts.Start("gateway", ("Auth:DevTokens", "false"));

        await using var client = await RealtimeClient.ConnectAsync(
            gateway, await accounts.TicketAsync(User.Create().Token), AccountSystem.AppUrl);
    }

    [Fact]
    public async Task Development_ticket_is_worth_nothing_unless_it_is_switched_on()
    {
        await using var gateway = accounts.Start("gateway", ("Auth:DevTokens", "false"));

        await using var client = await RealtimeClient.OpenAsync(gateway, User.Create().Token, AccountSystem.AppUrl);

        Assert.Equal(4001, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Ticket_is_in_no_log_no_trace_and_no_key_of_Valkey()
    {
        // As somebody would set it to look for a problem. The recorder sees more than the output has: LogTests covers
        // what the framework writes about the URL.
        await using var gateway = accounts.Start("gateway");
        await using var valkey = await accounts.Valkey.ConnectAsync();
        var session = await accounts.SignInNewAsync();
        var used = await accounts.TicketAsync(session.AccessToken);
        var unused = await accounts.TicketAsync(session.AccessToken);
        await using (var client = await RealtimeClient.ConnectAsync(gateway, used, AccountSystem.AppUrl))
        {
            await using var again = await RealtimeClient.OpenAsync(gateway, used, AccountSystem.AppUrl);
            Assert.Equal(4001, await again.WaitForCloseAsync());
            await using var foreign = await RealtimeClient.OpenAsync(gateway, unused, "http://evil.test");
        }

        await gateway.DisposeAsync(); // Ends the spans of the connections.

        Assert.Contains(accounts.Logs.Entries, entry =>
            entry.StartsWith("span Microsoft.AspNetCore", StringComparison.Ordinal)
            && entry.Contains("/rt/v1", StringComparison.Ordinal));
        var written = accounts.Logs.Entries.Where(entry =>
            !entry.Contains("Microsoft.AspNetCore.Hosting.Diagnostics", StringComparison.Ordinal)).ToArray();
        foreach (var ticket in new[] { used, unused })
        {
            Assert.DoesNotContain(written, entry => entry.Contains(ticket, StringComparison.Ordinal));
            Assert.DoesNotContain(
                await TicketKeysAsync(valkey), key => key.Contains(ticket, StringComparison.Ordinal));
        }
    }

    private static async Task<IReadOnlyList<string>> TicketKeysAsync(StackExchange.Redis.ConnectionMultiplexer valkey)
    {
        var keys = new List<string>();
        await foreach (var key in valkey.GetServers().Single().KeysAsync(pattern: "rt:ticket:*"))
        {
            keys.Add(key.ToString());
        }

        return keys;
    }

    private static async Task<string> FirstAnswerAsync(RealtimeClient client)
    {
        try
        {
            await client.SendAsync(
                "hello", new { client = new { name = "test", version = "1" }, capabilities = Array.Empty<string>() });
            return (await client.TryReceiveAsync())?.GetProperty("type").GetString() ?? $"{client.CloseCode}";
        }
        catch (System.Net.WebSockets.WebSocketException)
        {
            return $"{client.CloseCode}"; // Closed before hello was sent.
        }
    }
}
