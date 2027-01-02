using System.Net;
using ChatCore.Presence.Infrastructure;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>
/// The tests about presence share two systems, and those of one system run one after the other: a system of their own for
/// each class would leave too few connections of the shared PostgreSQL server to the other tests.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PresenceTests : ICollectionFixture<PresenceSystem>
{
    public const string Name = "Presence";
}

/// <summary>The second system: what other people see. Apart only to save time, so that two halves of equal length run.</summary>
[CollectionDefinition(Name)]
public sealed class PresenceOfOthersTests : ICollectionFixture<PresenceSystem>
{
    public const string Name = "Presence of others";
}

/// <summary>For the same reason, but each class has a system of its own, whose Valkey server it stops or empties.</summary>
[CollectionDefinition(Name)]
public sealed class PresenceInterruptions
{
    public const string Name = "Presence interruptions";
}

/// <summary>Two gateways and a worker.</summary>
public sealed class PresenceSystem(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    public ValkeyServer Valkey { get; } = new();

    public TestSystem System { get; private set; } = null!;

    public ConnectionMultiplexer Client { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await Valkey.InitializeAsync();
        System = new TestSystem(postgreSql, Valkey);
        await System.InitializeAsync();
        System.Start("worker");
        Client = await Valkey.ConnectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await System.DisposeAsync();
        await Valkey.DisposeAsync();
    }

    public async Task WaitForStatusAsync(User user, string status, TimeSpan limit)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (await StatusAsync(user) != status)
        {
            Assert.True(TimeProvider.System.GetElapsedTime(started) < limit, $"Not {status} after {limit}");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    public async Task<string?> StatusAsync(User user) =>
        await Client.GetDatabase().HashGetAsync($"presence:state:{user.Id}", "status");
}

/// <summary>FR-062 from the connection to Valkey and PostgreSQL; the rules of time are in <see cref="PresenceStoreContract"/>.</summary>
[Collection(PresenceTests.Name)]
public sealed class PresenceTrackingTests(PresenceSystem presence)
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);
    private TestSystem System => presence.System;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Opening_and_closing_the_app_is_noted_within_10_seconds_and_stored()
    {
        var alice = User.Create();
        await System.StorePeopleAsync();
        var client = await RealtimeClient.ConnectAsync(System.Gateway1, alice);
        await presence.WaitForStatusAsync(alice, "online", _limit);
        await Task.Delay(TimeSpan.FromSeconds(6), Token); // Not within the pause between changes.

        var closedAt = TimeProvider.System.GetUtcNow();
        await client.DisposeAsync();

        await presence.WaitForStatusAsync(alice, "offline", _limit);
        await WaitForStoredAsync(alice, closedAt);
    }

    [Fact]
    public async Task Person_moves_from_a_stopping_gateway_to_another_without_going_offline()
    {
        var bob = User.Create();
        await using var stopping = System.Start("gateway");
        await using var before = await RealtimeClient.ConnectAsync(stopping, bob);
        await presence.WaitForStatusAsync(bob, "online", _limit);

        await stopping.DisposeAsync();
        await using var after = await RealtimeClient.ConnectAsync(System.Gateway1, bob);

        // A change would stay for 10 s at least, so this sees every one.
        for (var seconds = 0; seconds < 12; seconds++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), Token);
            Assert.Equal("online", await presence.StatusAsync(bob));
        }

        // The stopped gateway has reported its connection as closed, instead of leaving it to run out.
        Assert.Equal(1, await presence.Client.GetDatabase().SortedSetLengthAsync($"presence:{bob.Id}"));
    }

    /// <summary>A browser slows down the timer of a tab in the background, but messages still get their answers.</summary>
    [Fact]
    public async Task Every_frame_is_a_sign_of_life()
    {
        var grace = User.Create();
        await using var client = await RealtimeClient.ConnectAsync(System.Gateway1, grace);
        await presence.WaitForStatusAsync(grace, "online", _limit);
        var before = await EndsAtAsync();
        await Task.Delay(TimeSpan.FromSeconds(11), Token);

        await client.SendAsync("activity", new { state = "hidden" });
        await Task.Delay(TimeSpan.FromSeconds(1), Token);

        Assert.True(await EndsAtAsync() > before + 10_000);

        async Task<double> EndsAtAsync() =>
            Assert.Single(await presence.Client.GetDatabase().SortedSetRangeByRankWithScoresAsync($"presence:{grace.Id}")).Score;
    }

    [Fact]
    public async Task Connection_of_a_gateway_that_was_killed_is_settled_by_one_that_is_left()
    {
        var carol = User.Create();
        _ = System.Gateway1;
        // What a gateway leaves behind that died 58 s after the last ping.
        var store = new ValkeyPresenceStore(presence.Client);
        await store.SeeAsync(carol.Id, Cluster.NewId(), TimeProvider.System.GetUtcNow().AddSeconds(-58));
        Assert.Equal("online", await presence.StatusAsync(carol));

        // 2 s are left of its life.
        await presence.WaitForStatusAsync(carol, "offline", TimeSpan.FromSeconds(6));
    }

    [Fact]
    public async Task About_somebody_who_hides_nothing_is_stored()
    {
        var (dave, eve) = (User.Create(), User.Create());
        await System.StorePeopleAsync();
        await System.ExecuteAsync($"UPDATE identity.users SET presence_hidden = true WHERE id = '{dave.Id}'");
        await using var ofDave = await RealtimeClient.ConnectAsync(System.Gateway1, dave);
        await using var ofEve = await RealtimeClient.ConnectAsync(System.Gateway1, eve);

        // The note is written together with the status.
        await presence.WaitForStatusAsync(dave, "online", _limit);
        await WaitForStoredAsync(eve, DateTimeOffset.UnixEpoch);
        while (await presence.Client.GetDatabase().HashExistsAsync("presence:unsaved", dave.Id.ToString()))
        {
            await Task.Delay(50, Token);
        }

        Assert.Equal(0, await System.CountAsync($"presence.last_seen WHERE user_id = '{dave.Id}'"));
    }

    [Fact]
    public async Task Metrics_count_the_people_on_screen_and_the_changes()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync();
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var gateway = System.Start("gateway");
        using var metrics = new GaugeReader(
            gateway, "chat_presence_subscriptions", "chat_presence_frames_total", "chat_presence_publishes_total");
        await using (var viewer = await Viewer.OpenAsync(gateway, alice, bob.Id, Cluster.NewId()))
        {
            await viewer.WaitAsync(bob.Id, "offline", _limit);
            await using var ofBob = await RealtimeClient.ConnectAsync(gateway, bob);
            await viewer.WaitAsync(bob.Id, "online", _limit);

            Assert.Equal(2, metrics.Read("chat_presence_subscriptions"));
            Assert.Equal(viewer.Frames.Count, metrics.Read("chat_presence_frames_total"));
            // Alice and Bob have come; whoever has left a test before may be settled by this gateway, too.
            Assert.True(metrics.Read("chat_presence_publishes_total") >= 2);
        }

        var started = TimeProvider.System.GetTimestamp();
        while (metrics.Read("chat_presence_subscriptions") > 0)
        {
            Assert.True(TimeProvider.System.GetElapsedTime(started) < _limit, "Still subscribed");
            await Task.Delay(50, Token);
        }
    }

    [Fact]
    public async Task Switched_off_nothing_is_noted()
    {
        var frank = User.Create();
        await using var gateway = System.Start("gateway", ("Features:presence.status", "false"));
        await using var client = await RealtimeClient.ConnectAsync(gateway, frank, Viewer.Capability);
        await client.SendAsync("presence_subscribe", new { user_ids = new[] { frank.Id } });
        var error = await client.ReceiveAsync();
        Assert.Equal("capability_not_negotiated", error.GetProperty("data").GetProperty("code").GetString());
        await Task.Delay(500, Token);

        Assert.Null(await presence.StatusAsync(frank));
    }

    private async Task WaitForStoredAsync(User user, DateTimeOffset since)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (await System.CountAsync(
            $"presence.last_seen WHERE user_id = '{user.Id}' AND last_seen_at >= '{since.AddSeconds(-1):O}'") == 0)
        {
            Assert.True(TimeProvider.System.GetElapsedTime(started) < _limit, "Not stored");
            await Task.Delay(100, Token);
        }
    }
}

/// <summary>Apart, because these tests take Valkey away.</summary>
[Collection(PresenceInterruptions.Name)]
public sealed class PresenceWithoutValkeyTests(PresenceSystem presence) : IClassFixture<PresenceSystem>
{
    private TestSystem System => presence.System;

    [Fact]
    public async Task Nobody_goes_offline_because_Valkey_was_away_and_messages_do_not_wait_for_presence()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofAlice = await RealtimeClient.ConnectAsync(System.Gateway1, alice);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await presence.WaitForStatusAsync(alice, "online", TimeSpan.FromSeconds(5));
        await presence.WaitForStatusAsync(bob, "online", TimeSpan.FromSeconds(5));

        await presence.Valkey.StopAsync();
        using var sent = await System.SendAsync(alice, conversation, "without Valkey");
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        await presence.Valkey.StartEmptyAsync(); // Nothing of what was known is left.

        // The gateways tell again who is connected; no ping is needed for it.
        await presence.WaitForStatusAsync(alice, "online", TimeSpan.FromSeconds(15));
        await presence.WaitForStatusAsync(bob, "online", TimeSpan.FromSeconds(15));
        Assert.Equal("resync_required", (await ofBob.ReceiveAsync(TimeSpan.FromSeconds(15))).GetProperty("type").GetString());
        await System.SentAsync(alice, conversation, "with Valkey");
        Assert.Equal("message.new", (await ofBob.ReceiveAsync()).GetProperty("type").GetString());
    }
}

/// <summary>Apart from the other one, after which nobody can connect for a while: Valkey has lost the data epoch.</summary>
[Collection(PresenceInterruptions.Name)]
public sealed class PresenceDuringInterruptionTests(PresenceSystem presence) : IClassFixture<PresenceSystem>
{
    private TestSystem System => presence.System;

    [Fact]
    public async Task Status_does_not_stay_on_the_screen_when_nobody_can_say_any_more_whether_it_is_true()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync();
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "online", TimeSpan.FromSeconds(10));

        await presence.Valkey.StopAsync();
        await viewer.WaitAsync(bob.Id, "hidden", TimeSpan.FromSeconds(45));

        await presence.Valkey.StartAgainAsync();
        await viewer.WaitAsync(bob.Id, "online", TimeSpan.FromSeconds(20));
    }
}
