using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>FR-080, INV-40: a browser receives notifications for the person who is signed in there, and for nobody else.</summary>
public sealed class AT_FR080_PushSubscriptions(AT_FR080_PushSubscriptions.PushCluster push)
    : IClassFixture<AT_FR080_PushSubscriptions.PushCluster>
{
    private const string Route = "/v1/push/subscriptions";
    private const string Table = "notification.push_subscriptions";

    /// <summary>An api with the flag on.</summary>
    public sealed class PushCluster(PostgreSqlFixture postgreSql, ValkeyFixture valkey) : IAsyncLifetime
    {
        public Cluster Cluster { get; } = new(postgreSql, valkey);

        public RoleHost Api { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            await Cluster.InitializeAsync();
            Api = Cluster.Start("api", ("Features:notifications.push", "true"));
        }

        public ValueTask DisposeAsync() => Cluster.DisposeAsync();
    }

    [Fact]
    public async Task Browser_gets_the_key_and_stores_its_subscription_for_this_person_and_device()
    {
        var user = User.Create();
        using var browser = new PushBrowser();

        using var key = await push.Cluster.GetAsync(user, "/v1/push/vapid-public-key", push.Api);
        var id = await StoreAsync(user, browser);

        Assert.Equal(VapidKeys.Current.Public, (await ReadAsync(key)).GetProperty("public_key").GetString());
        Assert.Equal(1, await CountAsync(
            $"id = '{id}' AND user_id = '{user.Id}' AND device_id = '{user.DeviceId}' AND endpoint = '{browser.Endpoint}' AND provider = 'webpush'"));
    }

    [Fact]
    public async Task Confirming_it_again_changes_nothing_but_the_time()
    {
        var user = User.Create();
        using var browser = new PushBrowser();
        var first = await StoreAsync(user, browser);
        await push.Cluster.ExecuteAsync($"UPDATE {Table} SET confirmed_at = now() - interval '1 day', failure_count = 3 WHERE id = '{first}'");

        Assert.Equal(first, await StoreAsync(user, browser));

        Assert.Equal(1, await CountAsync($"user_id = '{user.Id}'"));
        Assert.Equal(1, await CountAsync($"id = '{first}' AND confirmed_at > now() - interval '1 minute' AND failure_count = 0"));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com.evil.example/send/x")]
    [InlineData("https://evil-fcm.googleapis.com/send/x")]
    [InlineData("https://googleapis.com/send/x")]
    [InlineData("https://push.apple.com/x")]
    [InlineData("https://evilpush.apple.com/x")]
    [InlineData("https://web.push.apple.com.evil.example/x")]
    [InlineData("http://fcm.googleapis.com/send/x")]
    [InlineData("https://fcm.googleapis.com:8443/send/x")]
    [InlineData("https://fcm.googleapis.com:443/send/x")]
    [InlineData("https://fcm.googleapis.com@evil.example/send/x")]
    [InlineData("https://user@fcm.googleapis.com/send/x")]
    [InlineData("https://fcm.googleapis.com./send/x")]
    [InlineData("https://fcm.googleapis.com\\@evil.example/send/x")]
    [InlineData("https://fcm.googleapis.com/send/x#y")]
    [InlineData("https://fcm.googleapis.com")]
    [InlineData("https://fcm.googleapis.com/send/ x")]
    [InlineData("https:/fcm.googleapis.com/send/x")]
    [InlineData("https://ｆcm.googleapis.com/send/x")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://[::1]/x")]
    [InlineData("https://localhost/x")]
    [InlineData("file:///etc/passwd")]
    [InlineData("nonsense")]
    public async Task INV40_address_that_is_no_known_push_service_is_refused(string endpoint)
    {
        var user = User.Create();
        using var browser = new PushBrowser();

        using var response = await PostAsync(user, browser.With(endpoint: endpoint));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("push.endpoint_not_allowed", (await ReadAsync(response)).GetProperty("code").GetString());
        Assert.Equal(0, await CountAsync($"user_id = '{user.Id}'"));
    }

    [Theory]
    [InlineData("fcm.googleapis.com")]
    [InlineData("updates.push.services.mozilla.com")]
    [InlineData("web.push.apple.com")]
    [InlineData("wns2-par02p.notify.windows.com")]
    [InlineData("FCM.googleapis.COM")]
    public async Task Addresses_of_the_known_push_services_are_accepted(string host)
    {
        using var browser = new PushBrowser(host);
        await StoreAsync(User.Create(), browser);
    }

    [Fact]
    public async Task Keys_that_could_encrypt_nothing_are_refused_by_name()
    {
        var user = User.Create();
        using var browser = new PushBrowser();
        var notOnTheCurve = System.Buffers.Text.Base64Url.EncodeToString([0x04, .. Enumerable.Repeat((byte)1, 64)]);

        foreach (var key in (string[])["", "!", "AAAA", notOnTheCurve, browser.PublicKey[..^2]])
        {
            using var response = await PostAsync(user, browser.With(p256dh: key));
            await AssertFieldAsync(response, "/keys/p256dh");
        }

        foreach (var secret in (string[])["", "AAAA", browser.PublicKey])
        {
            using var response = await PostAsync(user, browser.With(auth: secret));
            await AssertFieldAsync(response, "/keys/auth");
        }

        using var without = await PostAsync(user, new { });
        await AssertFieldAsync(without, "/endpoint");
        using var tooLong = await PostAsync(user, browser.With(endpoint: browser.Endpoint + new string('x', 2048)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);

        static async Task AssertFieldAsync(HttpResponseMessage response, string pointer)
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(pointer, (await ReadAsync(response)).GetProperty("errors")[0].GetProperty("pointer").GetString());
        }
    }

    [Fact]
    public async Task Browser_that_somebody_else_signs_in_to_belongs_to_them_alone()
    {
        var (anh, binh) = (User.Create(), User.Create());
        using var browser = new PushBrowser();
        var ofAnh = await StoreAsync(anh, browser);

        var ofBinh = await StoreAsync(binh, browser);

        Assert.NotEqual(ofAnh, ofBinh);
        Assert.Equal(0, await CountAsync($"user_id = '{anh.Id}'"));
        Assert.Equal(1, await CountAsync($"user_id = '{binh.Id}' AND endpoint = '{browser.Endpoint}'"));
        // The first person still knows the old ID, and it is worth nothing.
        using var deleted = await DeleteAsync(anh, ofAnh);
        Assert.Equal(HttpStatusCode.NotFound, deleted.StatusCode);
        Assert.Equal(1, await CountAsync($"id = '{ofBinh}'"));
    }

    [Fact]
    public async Task Two_people_who_store_the_same_browser_at_once_leave_one_owner()
    {
        for (var round = 0; round < 10; round++)
        {
            using var browser = new PushBrowser();
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => StoreAsync(User.Create(), browser)));
            Assert.Equal(1, await CountAsync($"endpoint = '{browser.Endpoint}'"));
        }
    }

    [Fact]
    public async Task New_address_of_a_device_takes_the_place_of_the_old_one()
    {
        var user = User.Create();
        using var before = new PushBrowser();
        using var after = new PushBrowser();
        await StoreAsync(user, before);
        await StoreAsync(user.OnAnotherDevice(), new PushBrowser());

        await StoreAsync(user, after);

        Assert.Equal(2, await CountAsync($"user_id = '{user.Id}'"));
        Assert.Equal(0, await CountAsync($"endpoint = '{before.Endpoint}'"));
    }

    [Fact]
    public async Task Of_many_browsers_the_one_confirmed_longest_ago_makes_room_also_when_several_come_at_once()
    {
        // Several rounds, because without taking turns only some of them go wrong.
        for (var round = 0; round < 15; round++)
        {
            var user = User.Create();
            var oldest = await StoreAsync(user.OnAnotherDevice(), new PushBrowser());
            await push.Cluster.ExecuteAsync(
                $"UPDATE {Table} SET confirmed_at = now() - interval '1 hour' WHERE id = '{oldest}'");

            await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => StoreAsync(user.OnAnotherDevice(), new PushBrowser())));

            Assert.Equal(10, await CountAsync($"user_id = '{user.Id}'"));
            Assert.Equal(0, await CountAsync($"id = '{oldest}'"));
        }
    }

    [Fact]
    public async Task Turning_it_off_deletes_only_the_own_one()
    {
        var (owner, other) = (User.Create(), User.Create());
        var id = await StoreAsync(owner, new PushBrowser());

        using var foreign = await DeleteAsync(other, id);
        using var missing = await DeleteAsync(other, Cluster.NewId());
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(1, await CountAsync($"id = '{id}'"));

        using var own = await DeleteAsync(owner, id);
        using var again = await DeleteAsync(owner, id);
        Assert.Equal(HttpStatusCode.NoContent, own.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(0, await CountAsync($"id = '{id}'"));
    }

    [Fact]
    public async Task Switched_off_there_is_no_key_and_nothing_new_but_turning_off_works()
    {
        var user = User.Create();
        var id = await StoreAsync(user, new PushBrowser());
        using var browser = new PushBrowser();
        // The api of the cluster has the default, which is off until pushes are really sent (STORY-0802).
        using var key = await push.Cluster.GetAsync(user, "/v1/push/vapid-public-key");
        using var stored = await push.Cluster.CallAsync(HttpMethod.Post, Route, user, browser.Subscription);
        using var deleted = await push.Cluster.CallAsync(HttpMethod.Delete, $"{Route}/{id}", user);

        Assert.Equal(HttpStatusCode.NotFound, key.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, stored.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task Too_many_requests_are_refused_for_this_person_alone()
    {
        var api = push.Cluster.Start(
            "api", ("Features:notifications.push", "true"), ("RateLimits:PushSubscriptionPerUser:Permits", "2"));
        var user = User.Create();
        using var browser = new PushBrowser();
        for (var request = 0; request < 2; request++)
        {
            using var accepted = await push.Cluster.CallAsync(HttpMethod.Post, Route, user, browser.Subscription, api: api);
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        }

        using var refused = await push.Cluster.CallAsync(HttpMethod.Post, Route, user, browser.Subscription, api: api);
        using var other = new PushBrowser();
        using var somebodyElse = await push.Cluster.CallAsync(HttpMethod.Post, Route, User.Create(), other.Subscription, api: api);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, somebodyElse.StatusCode);
    }

    private async Task<Guid> StoreAsync(User user, PushBrowser browser)
    {
        using var response = await PostAsync(user, browser.Subscription);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ReadAsync(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> PostAsync(User user, object body) =>
        push.Cluster.CallAsync(HttpMethod.Post, Route, user, body, api: push.Api);

    private Task<HttpResponseMessage> DeleteAsync(User user, Guid id) =>
        push.Cluster.CallAsync(HttpMethod.Delete, $"{Route}/{id}", user, api: push.Api);

    private Task<long> CountAsync(string condition) => PostgreSqlFixture.QueryAsync<long>(
        push.Cluster.AdminConnectionString, $"SELECT count(*) FROM {Table} WHERE {condition}", TestContext.Current.CancellationToken);

    private static Task<JsonElement> ReadAsync(HttpResponseMessage response) => FLOW_F02_SendAcrossGateways.ReadAsync(response);
}

/// <summary>EVT-004: when a session ends, its browser gets nothing of this person any more.</summary>
[Collection(nameof(AccountTests))]
public sealed class AT_FR080_EndedSessions(AccountSystem accounts)
{
    [Fact]
    public async Task Ending_a_session_here_or_elsewhere_deletes_its_subscription_and_no_other()
    {
        var api = accounts.Start("api", ("Features:notifications.push", "true"));
        var email = await accounts.RegisterVerifiedAsync();
        var here = await SignInAsync(email, api);
        var remote = await SignInAsync(email, api);
        var leaving = await SignInAsync(email, api);

        using var ended = await accounts.SessionListAsync(HttpMethod.Delete, here.AccessToken, $"/{remote.SessionId}");
        using var signedOut = await accounts.PostSessionAsync("logout", leaving.Cookie);
        Assert.Equal(HttpStatusCode.NoContent, ended.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);

        await EventSystem.EventuallyAsync(async () => await CountAsync(remote) + await CountAsync(leaving) == 0, "they are deleted");
        Assert.Equal(1, await CountAsync(here));
    }

    [Fact]
    public async Task Device_that_has_signed_in_again_keeps_what_it_stored_since()
    {
        var api = accounts.Start("api", ("Features:notifications.push", "true"));
        var email = await accounts.RegisterVerifiedAsync();
        using var browser = new PushBrowser();
        var before = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        await StoreAsync(before, browser, api);
        var after = await TestSession.ReadAsync(await accounts.SignInAsync(email, device: before.DeviceId));
        await StoreAsync(after, browser, api);

        // The event about the session before arrives only now.
        using var signedOut = await accounts.PostSessionAsync("logout", before.Cookie);
        var probe = await SignInAsync(email, api);
        using var probeOut = await accounts.PostSessionAsync("logout", probe.Cookie);
        await EventSystem.EventuallyAsync(async () => await CountAsync(probe) == 0, "the events until here are handled");

        Assert.Equal(1, await CountAsync(after));
    }

    private async Task<TestSession> SignInAsync(string email, RoleHost api)
    {
        var session = await TestSession.ReadAsync(await accounts.SignInAsync(email));
        using var browser = new PushBrowser();
        await StoreAsync(session, browser, api);
        return session;
    }

    private static async Task StoreAsync(TestSession session, PushBrowser browser, RoleHost api)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/push/subscriptions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        request.Content = JsonContent.Create(browser.Subscription);
        using var response = await api.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private Task<long> CountAsync(TestSession session) => accounts.QueryAsync<long>(
        $"SELECT count(*) FROM notification.push_subscriptions WHERE session_id = '{session.SessionId}'");
}
