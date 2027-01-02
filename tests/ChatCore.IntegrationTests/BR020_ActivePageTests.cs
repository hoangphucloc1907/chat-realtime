using System.Collections.Concurrent;
using ChatCore.Presence.Application;
using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>The time of day moves when the test says so. Timers and pauses go on as usual.</summary>
internal sealed class MovedClock : TimeProvider
{
    private long _moved;

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow().AddTicks(Interlocked.Read(ref _moved));

    public void Move(double seconds) => Interlocked.Add(ref _moved, TimeSpan.FromSeconds(seconds).Ticks);
}

/// <summary>BR-020: who has the page in front of them, from the frames of a client to the answer that pushes need.</summary>
[Collection(PresenceTests.Name)]
public sealed class BR020_ActivePageTests(PresenceSystem presence)
{
    private readonly MovedClock _clock = new();

    private TestSystem System => presence.System;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RoleHost StartGateway(params (string Key, string Value)[] settings) =>
        System.Start("gateway", services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(_clock)), settings);

    private PresenceQuery Query => new(new ValkeyActivityStore(presence.Client), _clock);

    private async Task<bool> IsActiveAsync(User user) =>
        (await Query.FindLastVisibleAsync([user.Id])).GetValueOrDefault(user.Id).IsActive;

    /// <summary>The gateway has read what was sent before, and has had the time to note it.</summary>
    private static async Task SettleAsync(RealtimeClient client)
    {
        Assert.Empty(await client.DrainAsync());
        await Task.Delay(200, Token);
    }

    private async Task<RealtimeClient> OpenVisibleAsync(RoleHost gateway, User user)
    {
        var client = await RealtimeClient.ConnectAsync(gateway, user);
        await client.SendAsync("activity", new { state = "visible" });
        await SettleAsync(client);
        Assert.True(await IsActiveAsync(user));
        return client;
    }

    [Fact]
    public async Task Page_that_somebody_reads_for_ten_minutes_is_never_inactive()
    {
        var user = User.Create();
        await using var gateway = StartGateway();
        await using var client = await OpenVisibleAsync(gateway, user);

        for (var pings = 0; pings < 24; pings++)
        {
            // 25 s after the answer to the last ping, and 4 s on a slow network: the longest gap there may be.
            _clock.Move(29);
            Assert.True(await IsActiveAsync(user), $"Inactive before ping {pings}");
            await client.SendAsync("ping", new { });
            Assert.Equal("pong", (await client.ReceiveAsync()).GetProperty("type").GetString());
            await Task.Delay(100, Token);
        }
    }

    /// <summary>Another frame shortly before the ping must not make the gateway leave the ping out.</summary>
    [Fact]
    public async Task Other_frames_in_between_leave_no_gap()
    {
        var user = User.Create();
        await using var gateway = StartGateway();
        await using var client = await OpenVisibleAsync(gateway, user);
        _clock.Move(16);
        await client.SendAsync("mark_read", new { conversation_id = Cluster.NewId(), seq = 1 });
        await Task.Delay(200, Token); // Read before the clock moves on.
        _clock.Move(9);
        await SettleAsync(client);

        _clock.Move(29);

        Assert.True(await IsActiveAsync(user));
    }

    [Fact]
    public async Task Hidden_page_is_active_for_30_seconds_more()
    {
        var user = User.Create();
        await using var gateway = StartGateway();
        await using var client = await OpenVisibleAsync(gateway, user);
        _clock.Move(20);
        await client.SendAsync("activity", new { state = "hidden" });
        await SettleAsync(client);

        _clock.Move(29);
        await SettleAsync(client); // Its pings go on, and count for nothing.
        Assert.True(await IsActiveAsync(user));
        _clock.Move(2);
        Assert.False(await IsActiveAsync(user));

        await client.SendAsync("activity", new { state = "visible" });
        await SettleAsync(client);
        Assert.True(await IsActiveAsync(user));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Connection_that_ends_counts_for_30_seconds_after_its_last_sign(bool isGatewayStopped)
    {
        var user = User.Create();
        await using var gateway = StartGateway();
        var client = await OpenVisibleAsync(gateway, user);

        if (isGatewayStopped)
        {
            await gateway.DisposeAsync();
        }

        await client.DisposeAsync();
        await Task.Delay(300, Token);

        _clock.Move(20); // Stopping a gateway takes some seconds of its own.
        Assert.True(await IsActiveAsync(user));
        _clock.Move(11);
        Assert.False(await IsActiveAsync(user));
    }

    [Fact]
    public async Task Hidden_device_does_not_make_another_one_inactive()
    {
        var phone = User.Create();
        var laptop = phone.OnAnotherDevice();
        await using var gateway = StartGateway();
        await using var ofPhone = await OpenVisibleAsync(gateway, phone);
        await using var ofLaptop = await OpenVisibleAsync(gateway, laptop);

        await ofPhone.SendAsync("activity", new { state = "hidden" });
        _clock.Move(25);
        await SettleAsync(ofPhone);
        await SettleAsync(ofLaptop);
        _clock.Move(25);

        Assert.True(await IsActiveAsync(phone));
        _clock.Move(6);
        Assert.False(await IsActiveAsync(phone));
    }

    [Fact]
    public async Task Connection_that_was_replaced_says_nothing_more_about_its_device()
    {
        var user = User.Create();
        await using var before = StartGateway();
        await using var after = StartGateway();
        await using var old = await OpenVisibleAsync(before, user);
        await using var current = await RealtimeClient.ConnectAsync(after, user);
        await current.SendAsync("activity", new { state = "hidden" });
        await SettleAsync(current);

        // The old gateway learns only with the next ping that the device has moved.
        _clock.Move(25);
        await old.SendAsync("ping", new { });
        Assert.Equal(4002, await old.WaitForCloseAsync());
        await Task.Delay(200, Token);
        _clock.Move(6);
        Assert.False(await IsActiveAsync(user));

        // And its end takes nothing away from the new one.
        await current.SendAsync("activity", new { state = "visible" });
        await SettleAsync(current);
        Assert.True(await IsActiveAsync(user));
    }

    [Fact]
    public async Task Client_that_says_nothing_is_not_active()
    {
        var user = User.Create();
        await using var gateway = StartGateway();
        await using var client = await RealtimeClient.ConnectAsync(gateway, user);
        await SettleAsync(client);
        await client.SendAsync("activity", new { state = "hidden" });
        await SettleAsync(client);

        Assert.False(await IsActiveAsync(user));
    }

    [Fact]
    public async Task It_works_without_the_feature_presence_and_for_people_who_hide()
    {
        var user = User.Create();
        await System.StorePeopleAsync();
        await System.ExecuteAsync($"UPDATE identity.users SET presence_hidden = true WHERE id = '{user.Id}'");
        await using var gateway = StartGateway(("Features:presence.status", "false"));

        await using var client = await OpenVisibleAsync(gateway, user);

        Assert.Null(await presence.StatusAsync(user));
    }

    [Theory]
    [InlineData("""{"state":"sleeping"}""")]
    [InlineData("""{"state":true}""")]
    [InlineData("{}")]
    [InlineData("\"visible\"")]
    public async Task Frame_that_is_not_as_in_the_contract_is_refused_and_changes_nothing(string data)
    {
        var user = User.Create();
        await using var gateway = StartGateway();
        await using var client = await RealtimeClient.ConnectAsync(gateway, user);
        var id = Cluster.NewId();
        await client.SendTextAsync($$"""{"v":1,"type":"activity","id":"{{id}}","data":{{data}}}""");

        var error = await client.ReceiveAsync();

        Assert.Equal("error", error.GetProperty("type").GetString());
        Assert.Equal("invalid_frame", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Equal(id, error.GetProperty("ref").GetGuid());
        await SettleAsync(client);
        Assert.False(await IsActiveAsync(user));
    }

    /// <summary>Somebody who has them on screen is told whether they are online, and nothing about their page.</summary>
    [Fact]
    public async Task Others_do_not_learn_whether_the_page_is_visible()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync();
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var client = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var viewer = await Viewer.OpenAsync(System.Gateway2, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "online", TimeSpan.FromSeconds(10));
        var told = viewer.Frames.Count;

        await client.SendAsync("activity", new { state = "visible" });
        await client.SendAsync("activity", new { state = "hidden" });
        await viewer.ListenAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(told, viewer.Frames.Count);
    }

    [Fact]
    public async Task Worker_answers_for_a_group_of_500_at_once()
    {
        var people = Enumerable.Range(0, 500).Select(_ => Cluster.NewId()).ToArray();
        var store = new ValkeyActivityStore(presence.Client);
        var now = TimeProvider.System.GetUtcNow();
        await store.SaveAsync([.. people.Select((person, index) =>
            new VisiblePage(person, Cluster.NewId(), now.AddSeconds(index % 2 == 0 ? -5 : -40)))]);
        await using var worker = System.Start("worker");

        var visible = await worker.Services.GetRequiredService<IPresenceQuery>().FindLastVisibleAsync(people);

        Assert.Equal(people.Order(), visible.Keys.Order());
        Assert.Equal(
            people.Where((_, index) => index % 2 == 0).Order(),
            visible.Where(each => each.Value.IsActive).Select(each => each.Key).Order());
    }

    [Fact]
    public async Task Later_time_stays_and_each_device_expires_for_itself()
    {
        var (user, device, database) = (Cluster.NewId(), Cluster.NewId(), presence.Client.GetDatabase());
        var store = new ValkeyActivityStore(presence.Client);
        var now = TimeProvider.System.GetUtcNow();
        await store.SaveAsync([new VisiblePage(user, device, now)]);
        await store.SaveAsync([new VisiblePage(user, device, now.AddSeconds(-20))]); // From a gateway that was held up.

        var latest = Assert.Single(await store.ReadLatestAsync([user, user, Cluster.NewId()]));
        Assert.Equal(now.ToUnixTimeMilliseconds(), latest.Value.ToUnixTimeMilliseconds());
        var left = (await database.HashFieldGetTimeToLiveAsync($"presence:active:{user}", [device.ToString()]))[0];
        Assert.InRange(left, 350_000, 360_000);
    }
}

/// <summary>What the gateway does while Valkey is away.</summary>
public sealed class PageActivityTests
{
    [Fact]
    public async Task After_an_interruption_the_last_times_are_written_by_themselves()
    {
        var (clock, store) = (new MovedClock(), new InterruptedStore());
        using var activity = new PageActivity(store, clock, NullLogger<PageActivity>.Instance);
        var (first, second, gone) = (Cluster.NewId(), Cluster.NewId(), Cluster.NewId());
        await activity.StartAsync(TestContext.Current.CancellationToken);
        store.IsAway = true;
        activity.Visible(gone, gone);
        clock.Move(31);
        activity.Visible(first, first);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        clock.Move(5);
        activity.Visible(second, second); // Neither waits nor throws.
        activity.Visible(first, first);
        var last = clock.GetUtcNow();
        await Task.Delay(1_500, TestContext.Current.CancellationToken);
        Assert.Empty(store.Saved);

        store.IsAway = false;
        await Task.Delay(1_500, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { first, second }.Order(), store.Saved.Keys.Order());
        Assert.InRange((store.Saved[first] - last).TotalSeconds, -1, 1); // Not the time of the first attempt.
        await activity.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task What_waits_when_the_gateway_stops_is_written()
    {
        var store = new InterruptedStore { IsAway = true };
        using var activity = new PageActivity(store, TimeProvider.System, NullLogger<PageActivity>.Instance);
        await activity.StartAsync(TestContext.Current.CancellationToken);
        var user = Cluster.NewId();
        activity.Visible(user, user);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        store.IsAway = false;

        await activity.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(store.Saved.ContainsKey(user));
    }

    private sealed class InterruptedStore : IActivityStore
    {
        public volatile bool IsAway;

        public ConcurrentDictionary<Guid, DateTimeOffset> Saved { get; } = new();

        public Task SaveAsync(IReadOnlyCollection<VisiblePage> pages)
        {
            if (IsAway)
            {
                return Task.FromException(new TimeoutException("Valkey is away"));
            }

            foreach (var page in pages)
            {
                Saved[page.UserId] = page.At;
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ReadLatestAsync(IReadOnlyCollection<Guid> userIds) =>
            throw new NotSupportedException();
    }
}

/// <summary>Apart, because this test takes Valkey away.</summary>
[Collection(PresenceInterruptions.Name)]
public sealed class ActivePageWithoutValkeyTests(PresenceSystem presence) : IClassFixture<PresenceSystem>
{
    [Fact]
    public async Task Open_page_counts_again_after_Valkey_was_away_and_messages_went_on()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await presence.System.CreateConversationAsync(alice.Id, bob.Id);
        await using var client = await RealtimeClient.ConnectAsync(presence.System.Gateway1, alice);
        await client.DrainAsync();

        await presence.Valkey.StopAsync();
        await client.SendAsync("activity", new { state = "visible" });
        await presence.System.SentAsync(bob, conversation, "without Valkey");
        await presence.Valkey.StartEmptyAsync();

        var query = new PresenceQuery(new ValkeyActivityStore(presence.Client), TimeProvider.System);
        for (var tries = 0; ; tries++)
        {
            try
            {
                if ((await query.FindLastVisibleAsync([alice.Id])).GetValueOrDefault(alice.Id).IsActive)
                {
                    return;
                }
            }
            catch (RedisException)
            {
                // The connection of the test is not back yet.
            }

            Assert.True(tries < 60, "Not active again after 30 s");
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }
    }
}
