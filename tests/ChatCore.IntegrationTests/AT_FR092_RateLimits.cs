using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using ChatCore.Platform.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>FR-092, BR-025: sending is limited per user and per conversation; without Valkey per process (FM-13).</summary>
public sealed class AT_FR092_RateLimits(Cluster cluster, PostgreSqlFixture postgreSql) : IClassFixture<Cluster>
{
    // Slow enough that nothing refills during a test, with the numbers of BR-025.
    private static readonly (string, string)[] _limits =
    [
        ("RateLimits:SendPerUser:Permits", "20"), ("RateLimits:SendPerUser:Seconds", "3600"),
        ("RateLimits:SendPerConversation:Permits", "60"), ("RateLimits:SendPerConversation:Seconds", "3600"),
    ];

    [Fact]
    public async Task Given_more_messages_than_allowed_returns_429_with_Retry_After_and_stores_nothing_more()
    {
        await using var first = cluster.Start("api", _limits);
        await using var second = cluster.Start("api", _limits);
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        // Through two processes at the same time.
        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(index =>
            SendAsync(index % 2 == 0 ? first : second, alice, conversation)));

        Assert.Equal(20, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        var rejected = responses.Where(response => response.StatusCode == HttpStatusCode.TooManyRequests).ToArray();
        Assert.Equal(10, rejected.Length);
        Assert.Equal(20, await cluster.LastSeqAsync(conversation));
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(rejected[0]);
        Assert.Equal("rate_limited", problem.GetProperty("code").GetString());
        Assert.Equal("/problems/rate-limited", problem.GetProperty("type").GetString());
        var seconds = problem.GetProperty("retry_after_seconds").GetInt32();
        Assert.InRange(seconds, 1, 180); // 3,600 s for 20 messages.
        Assert.Equal(seconds.ToString(CultureInfo.InvariantCulture), rejected[0].Headers.GetValues("Retry-After").Single());
    }

    [Fact]
    public async Task Given_a_full_conversation_rejects_further_members()
    {
        await using var api = cluster.Start("api", _limits);
        var members = Enumerable.Range(0, 4).Select(_ => User.Create()).ToArray();
        var conversation = await cluster.CreateConversationAsync([.. members.Select(member => member.Id)]);
        foreach (var member in members[..3])
        {
            for (var message = 0; message < 20; message++)
            {
                using var accepted = await SendAsync(api, member, conversation);
                Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
            }
        }

        using var response = await SendAsync(api, members[3], conversation);
        var elsewhere = await cluster.CreateConversationAsync(members[3].Id);
        using var other = await SendAsync(api, members[3], elsewhere);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("invalid")]
    [InlineData("disconnect")]
    public async Task Outsiders_cannot_use_up_the_limit_of_a_conversation(string how)
    {
        await using var api = cluster.Start("api", _limits);
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        for (var outsider = 0; outsider < 5; outsider++)
        {
            var attacker = User.Create();
            for (var message = 0; message < 20; message++)
            {
                if (how == "disconnect")
                {
                    await SendAndDisconnectAsync(api, attacker, conversation);
                    continue;
                }

                using var refused = await cluster.SendContentAsync(
                    attacker, conversation, how == "valid" ? Cluster.TextBody("x") : JsonContent.Create(new { type = "text" }), api);
                Assert.Equal(how == "valid" ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest, refused.StatusCode);
            }

            // Their own limit counts these attempts; a request that was cut off may not have arrived.
            using var limited = await SendAsync(api, attacker, conversation);
            Assert.True(how == "disconnect" || limited.StatusCode == HttpStatusCode.TooManyRequests);
        }

        // The bucket of the conversation was not touched.
        var valkey = cluster.Api.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        Assert.False(await valkey.KeyExistsAsync($"rl:send_per_conversation:{conversation}"));
        using var response = await SendAsync(api, alice, conversation);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Outsider_gets_404_also_when_the_conversation_is_at_its_limit()
    {
        await using var api = cluster.Start(
            "api", [.. _limits[..2], ("RateLimits:SendPerConversation:Permits", "1"), ("RateLimits:SendPerConversation:Seconds", "3600")]);
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        (await SendAsync(api, alice, conversation)).Dispose();
        using var member = await SendAsync(api, alice, conversation);

        using var outsider = await SendAsync(api, User.Create(), conversation);

        Assert.Equal(HttpStatusCode.TooManyRequests, member.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);
    }

    [Fact]
    public async Task Message_rejected_by_the_conversation_limit_does_not_count_for_the_user()
    {
        await using var api = cluster.Start(
            "api", [.. _limits[..2], ("RateLimits:SendPerConversation:Permits", "1"), ("RateLimits:SendPerConversation:Seconds", "3600")]);
        var alice = User.Create();
        var busy = await cluster.CreateConversationAsync(alice.Id);
        for (var message = 0; message < 30; message++)
        {
            (await SendAsync(api, alice, busy)).Dispose();
        }

        using var elsewhere = await SendAsync(api, alice, await cluster.CreateConversationAsync(alice.Id));

        Assert.Equal(HttpStatusCode.Created, elsewhere.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_Valkey_every_process_limits_on_its_own_and_answers_quickly(bool hangs)
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start(); // Accepts connections and never answers.
        var address = hangs ? $"127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}" : "127.0.0.1:1";
        await using var api = cluster.Start(
            "api", [.. _limits, ("Redis:Configuration", $"{address},connectTimeout=300")]);
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        (await SendAsync(api, User.Create(), conversation)).Dispose(); // Warm-up, not measured.
        var watch = Stopwatch.StartNew();

        var statuses = new List<HttpStatusCode>();
        for (var message = 0; message < 25; message++)
        {
            using var response = await SendAsync(api, alice, conversation);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal(
            [.. Enumerable.Repeat(HttpStatusCode.Created, 20), .. Enumerable.Repeat(HttpStatusCode.TooManyRequests, 5)],
            statuses);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Shared_limit_applies_again_when_Valkey_is_back()
    {
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = new TestSystem(postgreSql, valkey);
        await system.InitializeAsync();
        await using var one = system.Start("api", _limits);
        await using var two = system.Start("api", _limits);
        var key = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());
        Assert.Equal(20, await CountAllowedAsync(key, one, two));

        await valkey.KillAsync();
        var during = RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId());
        Assert.Equal(40, await CountAllowedAsync(during, one, two)); // 20 per process.
        await valkey.StartAgainAsync();

        await EventSystem.EventuallyAsync(
            async () => await CountAllowedAsync(
                RateLimitKey.For(RateLimitScope.SendPerUser, Cluster.NewId()), one, two) == 20,
            "both processes use the shared limit again");
    }

    /// <summary>Sends the whole request and closes the connection without waiting for the answer.</summary>
    private static async Task SendAndDisconnectAsync(RoleHost api, User sender, Guid conversation)
    {
        var address = api.Client.BaseAddress!;
        var body = await Cluster.TextBody("x").ReadAsStringAsync(TestContext.Current.CancellationToken);
        var request = $"POST /v1/conversations/{conversation}/messages HTTP/1.1\r\nHost: {address.Authority}\r\n"
            + $"Authorization: Bearer {sender.Token}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}";
        using var client = new TcpClient();
        await client.ConnectAsync(address.Host, address.Port, TestContext.Current.CancellationToken);
        client.LingerState = new LingerOption(true, 0); // Reset instead of a polite end.
        await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(request), TestContext.Current.CancellationToken);
        await Task.Delay(Random.Shared.Next(4), TestContext.Current.CancellationToken);
    }

    private static async Task<int> CountAllowedAsync(RateLimitKey key, params RoleHost[] hosts)
    {
        var allowed = 0;
        for (var request = 0; request < 60; request++)
        {
            var limiter = hosts[request % hosts.Length].Services.GetRequiredService<IRateLimiter>();
            allowed += (await limiter.AcquireAsync([key], TestContext.Current.CancellationToken)).IsAllowed ? 1 : 0;
        }

        return allowed;
    }

    private Task<HttpResponseMessage> SendAsync(RoleHost api, User sender, Guid conversation) =>
        cluster.SendContentAsync(sender, conversation, Cluster.TextBody("x"), api);
}
