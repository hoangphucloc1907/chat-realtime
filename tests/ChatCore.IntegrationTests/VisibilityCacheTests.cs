using ChatCore.Presence.Application.Ports;
using ChatCore.Presence.Contracts;
using ChatCore.Presence.Infrastructure;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>The contract of the port VisibilityCache (extensibility §1).</summary>
public abstract class VisibilityCacheContract
{
    private static readonly DateTimeOffset _then = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private readonly Guid _viewer = Cluster.NewId();
    private readonly Guid _person = Cluster.NewId();

    private protected abstract IVisibilityCache Cache { get; }

    private protected abstract IPresenceStore Presence { get; }

    private PersonStatus Hidden => new(_person, "hidden", null);

    private async Task<PersonStatus?> LookAsync()
    {
        var view = await Cache.ReadAsync(_viewer, [_person]);
        Assert.True(view.IsViewerKnown || view.People.All(status => status is null));
        return Assert.Single(view.People);
    }

    private async Task StoreAsync(Guid user, bool isHiding, params Guid[]? visible) =>
        Assert.True(await Cache.TryStoreAsync(user, await Cache.ReadVersionAsync(user), isHiding, visible));

    /// <summary>The viewer may see the person, who is offline since then.</summary>
    private async Task ShareAsync()
    {
        await StoreAsync(_viewer, isHiding: false, _person);
        await Cache.StoreLastSeenAsync(_person, _then, isUnsaved: false);
        await StoreAsync(_person, isHiding: false, null);
    }

    [Fact]
    public async Task What_is_missing_is_neither_a_yes_nor_a_no()
    {
        Assert.False((await Cache.ReadAsync(_viewer, [_person])).IsViewerKnown);

        await StoreAsync(_viewer, isHiding: false, null); // Hiding is known, but not whom they may see.
        Assert.False((await Cache.ReadAsync(_viewer, [_person])).IsViewerKnown);

        await StoreAsync(_viewer, isHiding: false, _person);
        var view = await Cache.ReadAsync(_viewer, [_person]);
        Assert.True(view.IsViewerKnown);
        Assert.Null(Assert.Single(view.People)); // About the person nothing is known yet.
    }

    [Fact]
    public async Task Whoever_may_see_a_person_gets_their_state()
    {
        await ShareAsync();
        Assert.Equal(new PersonStatus(_person, "offline", _then), await LookAsync());

        await Presence.SeeAsync(_person, Cluster.NewId(), TimeProvider.System.GetUtcNow());

        Assert.Equal(new PersonStatus(_person, "online", null), await LookAsync());
    }

    [Fact]
    public async Task Somebody_who_was_never_here_is_offline()
    {
        await StoreAsync(_viewer, isHiding: false, _person);
        await Cache.StoreLastSeenAsync(_person, null, isUnsaved: false);
        await StoreAsync(_person, isHiding: false, null);

        Assert.Equal(new PersonStatus(_person, "offline", null), await LookAsync());
    }

    [Fact]
    public async Task Stranger_is_hidden_and_nobody_has_to_look_them_up()
    {
        await StoreAsync(_viewer, isHiding: false);
        await Presence.SeeAsync(_person, Cluster.NewId(), TimeProvider.System.GetUtcNow());

        Assert.Equal(Hidden, await LookAsync());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Hiding_works_in_both_directions(bool isViewerHiding, bool isPersonHiding)
    {
        await ShareAsync();
        await StoreAsync(_viewer, isViewerHiding, _person);
        await StoreAsync(_person, isPersonHiding, null);

        Assert.Equal(Hidden, await LookAsync());
    }

    [Fact]
    public async Task Forgotten_rights_are_missing_until_they_are_stored_again()
    {
        await ShareAsync();

        await Cache.ForgetAsync([_viewer], withHiding: false);
        Assert.False((await Cache.ReadAsync(_viewer, [_person])).IsViewerKnown);

        await StoreAsync(_viewer, isHiding: false, _person);
        Assert.NotNull(await LookAsync());
        await Cache.ForgetAsync([_person], withHiding: true);
        Assert.Null(await LookAsync());
    }

    [Fact]
    public async Task Answer_from_before_a_change_is_not_stored_after_it()
    {
        var before = await Cache.ReadVersionAsync(_viewer);
        await Cache.ForgetAsync([_viewer], withHiding: true);

        Assert.False(await Cache.TryStoreAsync(_viewer, before, isHiding: false, [_person]));
        Assert.False((await Cache.ReadAsync(_viewer, [_person])).IsViewerKnown);

        var after = await Cache.ReadVersionAsync(_viewer);
        await Cache.ForgetAsync([_viewer], withHiding: false);
        Assert.False(await Cache.TryStoreAsync(_viewer, after, isHiding: false, [_person]));
    }

    [Fact]
    public async Task Last_seen_only_gets_later_and_does_not_touch_somebody_who_is_online()
    {
        await ShareAsync();
        await Cache.StoreLastSeenAsync(_person, _then.AddDays(-1), isUnsaved: false);
        Assert.Equal(_then, (await LookAsync())?.LastSeenAt);

        await Cache.StoreLastSeenAsync(_person, _then.AddDays(1), isUnsaved: true);
        Assert.Equal(_then.AddDays(1), (await LookAsync())?.LastSeenAt);
        Assert.Equal(_then.AddDays(1), (await Presence.ReadUnsavedAsync(500))[_person]);

        await Presence.SeeAsync(_person, Cluster.NewId(), TimeProvider.System.GetUtcNow());
        await Cache.StoreLastSeenAsync(_person, _then.AddDays(2), isUnsaved: false);
        Assert.Equal(new PersonStatus(_person, "online", null), await LookAsync());
    }

    [Fact]
    public async Task Note_of_a_late_event_does_not_replace_a_later_one()
    {
        await Cache.StoreLastSeenAsync(_person, _then.AddMinutes(30), isUnsaved: true);
        await Cache.StoreLastSeenAsync(_person, _then, isUnsaved: true);

        Assert.Equal(_then.AddMinutes(30), (await Presence.ReadUnsavedAsync(500))[_person]);
    }

    /// <summary>The rights may be looked up before the event says when the person has shown the status again.</summary>
    [Fact]
    public async Task When_somebody_was_here_while_they_hid_is_noted_nowhere()
    {
        await ShareAsync();
        await StoreAsync(_person, isHiding: true, null);
        var (connection, now) = (Cluster.NewId(), TimeProvider.System.GetUtcNow());
        await Presence.SeeAsync(_person, connection, now);
        await Presence.SettleDueAsync(now.AddSeconds(61));

        Assert.DoesNotContain(_person, (await Presence.ReadUnsavedAsync(500)).Keys);
        await StoreAsync(_person, isHiding: false, null);
        var status = await LookAsync();
        Assert.Equal("offline", status?.Status);
        Assert.True(status?.LastSeenAt is null || status.LastSeenAt <= _then, $"{status}");

        // From now on it counts again.
        await Presence.SeeAsync(_person, connection, now.AddSeconds(80));
        await Presence.SettleDueAsync(now.AddSeconds(141));
        Assert.Equal(now.AddSeconds(80).ToUnixTimeMilliseconds(), (await LookAsync())?.LastSeenAt?.ToUnixTimeMilliseconds());
    }

    /// <summary>The connection may break right after the change, before the next sign of life.</summary>
    [Fact]
    public async Task Whoever_was_online_when_they_showed_the_status_again_is_not_last_seen_before_that()
    {
        await StoreAsync(_viewer, isHiding: false, _person);
        await StoreAsync(_person, isHiding: true, null);
        var now = TimeProvider.System.GetUtcNow();
        await Presence.SeeAsync(_person, Cluster.NewId(), now);
        await Cache.StoreLastSeenAsync(_person, now.AddSeconds(40), isUnsaved: true);
        await StoreAsync(_person, isHiding: false, null);
        await Presence.SettleDueAsync(now.AddSeconds(61));

        var status = await LookAsync();
        Assert.Equal("offline", status?.Status);
        Assert.Equal(now.AddSeconds(40).ToUnixTimeMilliseconds(), status?.LastSeenAt?.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task Questions_are_taken_once()
    {
        Question[] questions = [new(_viewer, IsViewer: true), new(_person, IsViewer: false)];
        await Cache.AskAsync(questions);
        await Cache.AskAsync(questions);

        Assert.Equal(questions.ToHashSet(), (await Cache.TakeQuestionsAsync()).ToHashSet());
        Assert.Empty(await Cache.TakeQuestionsAsync());
    }

    [Fact]
    public async Task Somebody_who_may_see_very_many_people_can_be_stored()
    {
        await StoreAsync(_viewer, isHiding: false, [.. Enumerable.Range(0, 20_000).Select(_ => Cluster.NewId()), _person]);
        await StoreAsync(_person, isHiding: true, null);

        Assert.Equal(Hidden, await LookAsync());
    }
}

public sealed class ValkeyVisibilityCacheTests(ValkeyVisibilityCacheTests.Server server)
    : VisibilityCacheContract, IClassFixture<ValkeyVisibilityCacheTests.Server>, IAsyncLifetime
{
    private ConnectionMultiplexer _valkey = null!;

    private protected override IVisibilityCache Cache => new ValkeyVisibilityCache(_valkey);

    private protected override IPresenceStore Presence => new ValkeyPresenceStore(_valkey);

    public async ValueTask InitializeAsync() => _valkey = await server.ConnectAsync();

    public ValueTask DisposeAsync() => _valkey.DisposeAsync();

    /// <summary>Not shared: a worker of another test would take the questions.</summary>
    public sealed class Server : ValkeyServer;
}

/// <summary>BR-016 and FR-063 in the worker: what the gateways find in the cache after something has happened.</summary>
[Collection(PresenceOfOthersTests.Name)]
public sealed class PresenceRightsTests(PresenceSystem presence)
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(5);

    private TestSystem System => presence.System;

    private ValkeyVisibilityCache Cache => new(presence.Client);

    [Fact]
    public async Task Members_of_a_conversation_see_each_other_as_long_as_both_are_in_it()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await System.StorePeopleAsync();
        await WaitAsync(alice, bob, "hidden");

        var group = await System.CreateGroupAsync(alice, bob);
        await WaitAsync(alice, bob, "offline");
        await WaitAsync(bob, alice, "offline");
        await WaitAsync(carol, bob, "hidden");

        await System.AddedAsync(alice, group, carol);
        await WaitAsync(carol, bob, "offline");
        await WaitAsync(bob, carol, "offline");

        await System.RemovedAsync(alice, group, bob);
        await WaitAsync(carol, bob, "hidden");
        await WaitAsync(bob, carol, "hidden");
        await WaitAsync(alice, carol, "offline");
    }

    [Fact]
    public async Task Whoever_hides_sees_nobody_and_is_seen_by_nobody()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await System.CreateGroupAsync(alice, bob);
        await WaitAsync(alice, bob, "offline");

        await HideAsync(bob, true);
        await WaitAsync(alice, bob, "hidden");
        await WaitAsync(bob, alice, "hidden");

        await HideAsync(bob, false);
        await WaitAsync(alice, bob, "offline");
        await WaitAsync(bob, alice, "offline");
    }

    /// <summary>Asks like a gateway until the answer is this one.</summary>
    private async Task WaitAsync(User viewer, User person, string status)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            var view = await Cache.ReadAsync(viewer.Id, [person.Id]);
            if (view.People[0]?.Status == status)
            {
                return;
            }

            await Cache.AskAsync([view.IsViewerKnown ? new Question(person.Id, false) : new Question(viewer.Id, true)]);
            Assert.True(
                TimeProvider.System.GetElapsedTime(started) < _limit, $"Not {status}, but {view.People[0]?.Status}");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private async Task HideAsync(User person, bool isHidden)
    {
        using var response = await System.CallAsync(
            HttpMethod.Patch, "/v1/me", person, new { presence_hidden = isHidden });
        Assert.True(response.IsSuccessStatusCode);
    }
}
