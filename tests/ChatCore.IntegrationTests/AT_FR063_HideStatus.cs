using System.Net;

namespace ChatCore.IntegrationTests;

internal static class Hiding
{
    public static async Task HideAsync(this TestSystem system, User person, bool isHidden)
    {
        using var response = await system.CallAsync(
            HttpMethod.Patch, "/v1/me", person, new { presence_hidden = isHidden });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>FR-063, BR-016, INV-45: whoever hides is seen by nobody and sees nobody.</summary>
[Collection(PresenceTests.Name)]
public sealed class AT_FR063_HideStatus(PresenceSystem presence)
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(10);

    /// <summary>From the answer of the request until everybody has been told (message-flows F08).</summary>
    private static readonly TimeSpan _switchLimit = TimeSpan.FromSeconds(5);

    private TestSystem System => presence.System;

    [Fact]
    public async Task Given_I_hide_then_nobody_sees_me_and_I_see_nobody_until_I_show_myself_again()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofAlice = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await using var ofBob = await Viewer.OpenAsync(System.Gateway2, bob, alice.Id);
        await ofAlice.WaitAsync(bob.Id, "online", _limit);
        await ofBob.WaitAsync(alice.Id, "online", _limit);

        await System.HideAsync(bob, true);
        Assert.Equal(Seen.Hidden, await ofAlice.WaitAsync(bob.Id, "hidden", _switchLimit));
        Assert.Equal(Seen.Hidden, await ofBob.WaitAsync(alice.Id, "hidden", _switchLimit));

        await System.HideAsync(bob, false);
        Assert.Equal(Seen.Online, await ofAlice.WaitAsync(bob.Id, "online", _switchLimit));
        Assert.Equal(Seen.Online, await ofBob.WaitAsync(alice.Id, "online", _switchLimit));
    }

    [Fact]
    public async Task What_somebody_does_who_hides_reaches_nobody()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.HideAsync(bob, true);
        await using var ofAlice = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await ofAlice.WaitAsync(bob.Id, "hidden", _limit);

        var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await ofAlice.ListenAsync(TimeSpan.FromSeconds(2));
        await ofBob.DisposeAsync();
        await ofAlice.ListenAsync(TimeSpan.FromSeconds(11));

        Assert.Equal([(bob.Id, Seen.Hidden)], ofAlice.Frames.Select(frame => (frame.User, frame.Seen)));
        Assert.Equal(0, await System.CountAsync($"presence.last_seen WHERE user_id = '{bob.Id}'"));
    }

    [Fact]
    public async Task Hiding_and_leaving_at_the_same_moment_does_not_tell_when()
    {
        var alice = User.Create();
        var people = Enumerable.Range(0, 10).Select(_ => User.Create()).ToArray();
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync([alice.Id, .. people.Select(person => person.Id)]);
        var clients = await Task.WhenAll(people.Select(person => RealtimeClient.ConnectAsync(System.Gateway2, person)));
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, [.. people.Select(person => person.Id)]);
        foreach (var person in people)
        {
            await viewer.WaitAsync(person.Id, "online", _limit);
        }

        await Task.WhenAll(people.Zip(clients).Select(async each =>
        {
            await Task.WhenAll(System.HideAsync(each.First, true), each.Second.DisposeAsync().AsTask());
        }));
        await viewer.ListenAsync(TimeSpan.FromSeconds(12));

        Assert.All(people, person => Assert.Equal(
            [Seen.Online, Seen.Hidden], viewer.Frames.Where(frame => frame.User == person.Id).Select(frame => frame.Seen)));
    }

    [Fact]
    public async Task Whoever_shows_the_status_again_does_not_tell_when_they_were_here_before()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.HideAsync(bob, true);
        var client = await RealtimeClient.ConnectAsync(System.Gateway2, bob);
        await client.DrainAsync();
        await client.DisposeAsync();
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, bob.Id);
        await viewer.WaitAsync(bob.Id, "hidden", _limit);
        await viewer.ListenAsync(TimeSpan.FromSeconds(11));

        var shownAt = TimeProvider.System.GetUtcNow();
        await System.HideAsync(bob, false);

        // The change itself is a sign of life, and the first one that others may know.
        var seen = await viewer.WaitAsync(bob.Id, "offline", _switchLimit);
        Assert.InRange(seen.LastSeenAt!.Value, shownAt.AddSeconds(-1), shownAt.AddSeconds(5));
    }

    [Fact]
    public async Task Every_reason_gives_the_same_answer()
    {
        var (alice, hides, stranger, watcher) = (User.Create(), User.Create(), User.Create(), User.Create());
        await System.StorePeopleAsync(); // An account that does not exist counts as hidden.
        await System.CreateConversationAsync(alice.Id, hides.Id, watcher.Id);
        await System.HideAsync(hides, true);
        await using var viewer = await Viewer.OpenAsync(System.Gateway1, alice, hides.Id, stranger.Id, Cluster.NewId());
        await viewer.WaitAsync(hides.Id, "hidden", _limit);
        await viewer.WaitAsync(stranger.Id, "hidden", _limit);
        await using var ofHidden = await Viewer.OpenAsync(System.Gateway1, hides, alice.Id, stranger.Id, Cluster.NewId());
        await ofHidden.WaitAsync(alice.Id, "hidden", _limit);
        await viewer.ListenAsync(TimeSpan.FromSeconds(1));
        await ofHidden.ListenAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(3, viewer.Frames.Count);
        Assert.Equal(3, ofHidden.Frames.Count);
        Assert.All([.. viewer.Frames, .. ofHidden.Frames], frame => Assert.Equal(Seen.Hidden, frame.Seen));
    }
}
