using System.Text.Json;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>FR-062 and BR-016: who is online, told to those who may know it. The viewer and the person use two gateways.</summary>
[Collection(PresenceOfOthersTests.Name)]
public sealed class AT_FR062_Presence(PresenceSystem presence)
{
    /// <summary>FR-062, second criterion.</summary>
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);

    /// <summary>Of a change of the rights (message-flows F08).</summary>
    private static readonly TimeSpan _rightsLimit = TimeSpan.FromSeconds(5);

    private TestSystem System => presence.System;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Given_a_shared_conversation_when_the_other_opens_and_closes_the_app_then_I_see_it_within_10_seconds()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        Assert.Null((await viewer.WaitAsync(bob.Id, "offline", _limit)).LastSeenAt); // Was never here.

        var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        Assert.Equal(Seen.Online, await viewer.WaitAsync(bob.Id, "online", _limit));

        await Task.Delay(TimeSpan.FromSeconds(3), Token);
        var closedAt = TimeProvider.System.GetUtcNow();
        await ofBob.DisposeAsync();
        var seen = await viewer.WaitAsync(bob.Id, "offline", _limit);
        Assert.InRange(seen.LastSeenAt!.Value, closedAt.AddSeconds(-1), closedAt.AddSeconds(2));
    }

    [Fact]
    public async Task Whoever_subscribes_is_told_the_current_state()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id, carol.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        // Carol was here long ago, and Valkey does not know her any more.
        var before = new DateTimeOffset(2026, 3, 1, 8, 30, 0, TimeSpan.Zero);
        await System.ExecuteAsync($"INSERT INTO presence.last_seen VALUES ('{carol.Id}', '{before:O}')");

        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id, carol.Id);

        await viewer.WaitAsync(bob.Id, "online", _limit);
        Assert.Equal(before, (await viewer.WaitAsync(carol.Id, "offline", _limit)).LastSeenAt);
    }

    [Fact]
    public async Task Stranger_former_member_and_unknown_person_give_the_same_answer()
    {
        var (alice, stranger, former, requested) = (User.Create(), User.Create(), User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        var group = await System.CreateGroupAsync(alice, former);
        await System.RemovedAsync(alice, group, former);
        // BR-019: has not accepted the conversation.
        var direct = await System.CreateConversationAsync(alice.Id, requested.Id);
        await System.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET request_state = 'pending'
             WHERE conversation_id = '{direct}' AND user_id = '{requested.Id}'
            """);
        await using var ofStranger = await RealtimeClient.ConnectAsync(System.Gateway2, stranger);
        await using var ofFormer = await RealtimeClient.ConnectAsync(System.Gateway2, former);
        await using var ofRequested = await RealtimeClient.ConnectAsync(System.Gateway2, requested);
        foreach (var person in new[] { stranger, former, requested })
        {
            await presence.WaitForStatusAsync(person, "online", _limit);
        }

        Guid[] people = [stranger.Id, former.Id, requested.Id, Cluster.NewId(), alice.Id];
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, people);
        foreach (var person in people)
        {
            Assert.Equal(Seen.Hidden, await viewer.WaitAsync(person, "hidden", _limit));
        }

        await ofStranger.DisposeAsync();
        await viewer.ListenAsync(TimeSpan.FromSeconds(8));

        Assert.Equal(people.Length, viewer.Frames.Count); // Nothing more, also when something happens.

        // The former member may not see those who stayed either.
        await using var viewerWhoLeft = await Viewer.OpenAsync(System.Gateway2, former, alice.Id);
        Assert.Equal(Seen.Hidden, await viewerWhoLeft.WaitAsync(alice.Id, "hidden", _limit));
    }

    [Fact]
    public async Task Rights_that_change_take_effect_without_a_new_connection()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "hidden", _limit);

        var first = await System.CreateGroupAsync(alice, bob);
        await viewer.WaitAsync(bob.Id, "online", _rightsLimit);

        var second = await System.CreateGroupAsync(alice);
        await System.AddedAsync(alice, second, bob);
        await System.RemovedAsync(alice, first, bob);
        await viewer.ListenAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(Seen.Online, viewer.Shown[bob.Id]); // Another conversation is left.

        await System.RemovedAsync(bob, second, bob);
        Assert.Equal(Seen.Hidden, await viewer.WaitAsync(bob.Id, "hidden", _rightsLimit));

        // Whoever leaves does not see the others either.
        await using var viewerWhoLeft = await Viewer.OpenAsync(System.Gateway2, bob, alice.Id);
        await viewerWhoLeft.WaitAsync(alice.Id, "hidden", _limit);
    }

    [Fact]
    public async Task New_direct_conversation_shows_the_status()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "hidden", _limit);

        using var opened = await System.CallAsync(
            HttpMethod.Post, "/v1/conversations/direct", alice, new { user_id = bob.Id });
        Assert.True(opened.IsSuccessStatusCode);

        await viewer.WaitAsync(bob.Id, "online", _rightsLimit);
    }

    [Fact]
    public async Task New_list_replaces_the_previous_one()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id, carol.Id);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "offline", _limit);
        await viewer.SubscribeAsync(carol.Id);
        await viewer.WaitAsync(carol.Id, "offline", _limit);

        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(System.Gateway2, carol);
        await viewer.WaitAsync(carol.Id, "online", _limit);
        await viewer.ListenAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("offline", viewer.Shown[bob.Id].Status);

        // An empty list ends it.
        await viewer.SubscribeAsync();
        await viewer.ListenAsync(TimeSpan.FromSeconds(2));
        var count = viewer.Frames.Count;
        await ofCarol.DisposeAsync();
        await viewer.ListenAsync(TimeSpan.FromSeconds(12));
        Assert.Equal(count, viewer.Frames.Count);
    }

    [Fact]
    public async Task More_than_100_people_are_cut_off_with_an_error()
    {
        var alice = User.Create();
        var people = Enumerable.Range(0, 101).Select(_ => User.Create().Id).ToArray();
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync([alice.Id, .. people]);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice);

        // Without the check of the contract, which does not allow it.
        var id = Cluster.NewId();
        await viewer.Client.SendTextAsync(JsonSerializer.Serialize(
            new { v = 1, type = "presence_subscribe", id, data = new { user_ids = people } }));

        var error = await viewer.Client.ReceiveAsync();
        Assert.Equal("error", error.GetProperty("type").GetString());
        Assert.Equal("payload_too_large", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Equal(id, error.GetProperty("ref").GetGuid());
        await viewer.WaitAsync(people[99], "offline", _limit);
        await viewer.ListenAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(people[..100].Order(), viewer.Shown.Keys.Order());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"user_ids":null}""")]
    [InlineData("""{"user_ids":"x"}""")]
    [InlineData("""{"user_ids":["x"]}""")]
    [InlineData("""{"user_ids":[1]}""")]
    public async Task List_that_is_not_as_in_the_contract_is_refused(string data)
    {
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, User.Create());

        await viewer.Client.SendTextAsync(
            $$"""{"v":1,"type":"presence_subscribe","id":"{{Cluster.NewId()}}","data":{{data}}}""");

        var error = await viewer.Client.ReceiveAsync();
        Assert.Equal("invalid_frame", error.GetProperty("data").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Client_that_changes_its_list_all_the_time_is_answered_once_per_second_and_for_the_last_list()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var others = Enumerable.Range(0, 30).Select(_ => User.Create().Id).ToArray();
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync([alice.Id, bob.Id, .. others]);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, others[0]);
        await viewer.WaitAsync(others[0], "offline", _limit);

        for (var round = 0; round < 30; round++)
        {
            await viewer.SubscribeAsync(others[round]);
        }

        await viewer.SubscribeAsync(bob.Id);
        await viewer.WaitAsync(bob.Id, "offline", TimeSpan.FromSeconds(4));

        Assert.True(viewer.Frames.Count <= 5, $"{viewer.Frames.Count} answers");
    }

    [Fact]
    public async Task Quick_reconnections_show_at_most_one_change_in_10_seconds_and_the_last_state()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "offline", _limit);

        // Away for 5.5 s each time, longer than a closed connection counts.
        for (var round = 0; round < 4; round++)
        {
            var gateway = round % 2 == 0 ? System.Gateway1 : System.Gateway2;
            await (await RealtimeClient.ConnectAsync(gateway, bob)).DisposeAsync();
            await viewer.ListenAsync(TimeSpan.FromSeconds(5.5));
        }

        await using var last = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await viewer.ListenAsync(TimeSpan.FromSeconds(11));

        var changes = viewer.Frames.Skip(1).ToArray();
        Assert.True(changes.Length >= 2);
        // Measured on arrival, so a little less than between the changes is possible.
        Assert.All(changes.Zip(changes.Skip(1)), pair => Assert.True((pair.Second.At - pair.First.At).TotalSeconds > 9.7));
        Assert.Equal("online", viewer.Shown[bob.Id].Status);
    }

    [Fact]
    public async Task Frames_lead_to_the_same_state_as_subscribing_again()
    {
        var alice = User.Create();
        var people = Enumerable.Range(0, 6).Select(_ => User.Create()).ToArray();
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        var ids = people.Select(person => person.Id).ToArray();
        await System.CreateGroupAsync(alice, people[..5]);
        var group = await System.CreateGroupAsync(alice, people[5]);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, ids);
        await viewer.ListenAsync(TimeSpan.FromSeconds(1));

        var clients = await Task.WhenAll(people.Select(person => RealtimeClient.ConnectAsync(System.Gateway2, person)));
        await viewer.ListenAsync(TimeSpan.FromSeconds(4));
        await clients[0].DisposeAsync();
        await clients[1].DisposeAsync();
        await System.HideAsync(people[1], true);
        await System.HideAsync(people[2], true);
        await System.RemovedAsync(alice, group, people[5]);
        await viewer.ListenAsync(TimeSpan.FromSeconds(12));
        await using var another = await Viewer.OpenAsync(System.Gateway2, alice.OnAnotherDevice(), ids);
        await another.ListenAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(["offline", "hidden", "hidden", "online", "online", "hidden"], ids.Select(id => viewer.Shown[id].Status));
        Assert.Equal(ids.Select(id => another.Shown[id]), ids.Select(id => viewer.Shown[id]));
        foreach (var client in clients)
        {
            await client.DisposeAsync();
        }
    }
}

/// <summary>What the gateway does without the sets of the worker, which it cannot make itself.</summary>
[Collection(PresenceInterruptions.Name)]
public sealed class PresenceWithoutRightsTests(PostgreSqlFixture postgreSql) : IAsyncLifetime
{
    private readonly ValkeyServer _valkey = new();
    private TestSystem _system = null!;

    public async ValueTask InitializeAsync()
    {
        await _valkey.InitializeAsync();
        _system = new TestSystem(postgreSql, _valkey);
        await _system.InitializeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _system.DisposeAsync();
        await _valkey.DisposeAsync();
    }

    [Fact]
    public async Task Missing_rights_mean_neither_yes_nor_never()
    {
        var (alice, bob, stranger) = (User.Create(), User.Create(), User.Create());
        await _system.CreateConversationAsync(alice.Id, bob.Id);
        await _system.StorePeopleAsync();
        await using var ofBob = await RealtimeClient.ConnectAsync(_system.Gateway1, bob);
        await using var ofStranger = await RealtimeClient.ConnectAsync(_system.Gateway1, stranger);
        await using var viewer = await Viewer.OpenAsync(_system.Gateway1, alice, bob.Id, stranger.Id);
        await viewer.ListenAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(viewer.Frames); // No worker is there to answer.

        _system.Start("worker");
        await viewer.WaitAsync(bob.Id, "online", TimeSpan.FromSeconds(5));
        await viewer.WaitAsync(stranger.Id, "hidden", TimeSpan.FromSeconds(5));

        // As after 10 minutes, or when Valkey has lost its data.
        await using var client = await _valkey.ConnectAsync();
        foreach (var pattern in new[] { "presence:*", "user:shares:*" })
        {
            await foreach (var key in client.GetServers()[0].KeysAsync(pattern: pattern))
            {
                await client.GetDatabase().KeyDeleteAsync(key);
            }
        }

        await using var later = await Viewer.OpenAsync(_system.Gateway1, alice.OnAnotherDevice(), bob.Id, stranger.Id);
        await later.WaitAsync(stranger.Id, "hidden", TimeSpan.FromSeconds(5));
        Assert.NotEqual("hidden", later.Shown.GetValueOrDefault(bob.Id)?.Status);
        await Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); // Signs of life are 10 s apart.
        await ofBob.SendAsync("ping", new { });
        await later.WaitAsync(bob.Id, "online", TimeSpan.FromSeconds(5));
    }
}
