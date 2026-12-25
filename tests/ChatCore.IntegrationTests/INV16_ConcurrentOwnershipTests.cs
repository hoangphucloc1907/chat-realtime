using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>
/// The ownership changes while members come and go (INV-16, BR-007). Most tests hold the lock of the group and let two
/// requests queue behind it in a known order: both have seen the state before, so only the check under the lock can refuse
/// the second one.
/// </summary>
public sealed class INV16_ConcurrentOwnershipTests(Cluster cluster) : IClassFixture<Cluster>, IAsyncLifetime
{
    private RoleHost _api = null!;

    public ValueTask InitializeAsync()
    {
        // Enough connections for transactions that are really open at the same time.
        _api = cluster.Start("api", cluster.ConnectionStringWithPool(40));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Transfer_to_somebody_who_leaves_or_is_removed_first_is_refused(bool leaves)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await cluster.RoleChangedAsync(alice, group, carol, "admin"); // 2

        var (goes, transfer) = await InOrderAsync(
            group, () => RemoveAsync(leaves ? bob : carol, group, bob), () => ChangeAsync(alice, group, bob, "owner"));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (goes, transfer));
        Assert.Equal((3, alice.Id), await StateAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData(true, HttpStatusCode.UnprocessableEntity)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    public async Task After_a_transfer_the_new_owner_neither_leaves_nor_is_removed(bool leaves, HttpStatusCode refusal)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await cluster.RoleChangedAsync(alice, group, carol, "admin"); // 2

        var (transfer, goes) = await InOrderAsync(
            group, () => ChangeAsync(alice, group, bob, "owner"), () => RemoveAsync(leaves ? bob : carol, group, bob));

        Assert.Equal((HttpStatusCode.OK, refusal), (transfer, goes));
        Assert.Equal((3, bob.Id), await StateAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Of_two_transfers_to_different_people_only_the_first_counts()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);

        var (first, second) = await InOrderAsync(
            group, () => ChangeAsync(alice, group, bob, "owner"), () => ChangeAsync(alice, group, carol, "owner"));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden), (first, second));
        Assert.Equal((2, bob.Id), await StateAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task The_same_transfer_twice_at_the_same_time_happens_once()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        var (first, second) = await InOrderAsync(
            group, () => ChangeAsync(alice, group, bob, "owner"), () => ChangeAsync(alice, group, bob, "owner"));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first, second));
        Assert.Equal((2, bob.Id), await StateAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task A_role_that_somebody_got_back_meanwhile_is_changed_again()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        // When the second request starts, bob is still a member and there seems to be nothing to do.
        var (promote, demote) = await InOrderAsync(
            group, () => ChangeAsync(alice, group, bob, "admin"), () => ChangeAsync(alice, group, bob, "member"));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (promote, demote));
        Assert.Equal((3, alice.Id), await StateAsync(group));
        Assert.Equal("system.role_changed", (await cluster.HistoryAsync(bob, group))[^1].GetProperty("type").GetString());
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.NotFound)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task Somebody_without_the_right_is_refused_without_waiting_for_the_lock(bool isMember, HttpStatusCode refusal)
    {
        var (alice, bob, carol, outsider) = (User.Create(), User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await using var held = await HeldConversation.LockAsync(cluster, group);

        // The lock is not released before the answer. A request that waits for it fails here instead of hanging.
        var status = await ChangeAsync(isMember ? carol : outsider, group, bob, "admin")
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(refusal, status);
    }

    [Fact]
    public async Task Last_owner_does_not_leave_when_somebody_was_added_first()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);

        var (add, leave) = await InOrderAsync(
            group, () => AddAsync(alice, group, bob), () => RemoveAsync(alice, group, alice));

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity), (add, leave));
        Assert.Equal((2, alice.Id), await StateAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Nobody_comes_into_a_group_whose_last_owner_has_left_first()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);

        var (leave, add) = await InOrderAsync(
            group, () => RemoveAsync(alice, group, alice), () => AddAsync(alice, group, bob));

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (leave, add));
        Assert.Equal((2, Guid.Empty), await StateAsync(group));
        Assert.Equal(0, await cluster.CountAsync($"messaging.conversation_members WHERE user_id = '{bob.Id}'"));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Nothing_is_sent_into_a_group_whose_last_owner_has_left_first()
    {
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice);

        var (leave, send) = await InOrderAsync(group, () => RemoveAsync(alice, group, alice), async () =>
        {
            using var response = await cluster.SendContentAsync(alice, group, Cluster.TextBody("x"), _api);
            return response.StatusCode;
        });

        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (leave, send));
        Assert.Equal((2, Guid.Empty), await StateAsync(group));
    }

    [Fact]
    public async Task Everything_at_once_never_leaves_a_group_without_its_one_owner()
    {
        var (transfers, archived) = (0L, 0);
        for (var round = 0; round < 20; round++)
        {
            var people = Enumerable.Range(0, 4).Select(_ => User.Create()).ToArray();
            // Every second group begins with its owner alone.
            var group = await cluster.CreateGroupAsync(people[0], round % 2 == 0 ? people[1..] : []);

            await Task.WhenAll(Enumerable.Range(0, 32).Select(index =>
            {
                var (one, other) = (people[index % 4], people[(index + 1 + (index / 4 % 3)) % 4]);
                return (index % 5) switch
                {
                    0 or 1 => ChangeAsync(one, group, other, "owner"),
                    2 => RemoveAsync(one, group, one),
                    3 => AddAsync(one, group, other),
                    _ => ChangeAsync(one, group, other, "admin"),
                };
            }));

            await cluster.AssertConsistentAsync(group);
            transfers += await cluster.CountAsync(
                $"messaging.messages WHERE conversation_id = '{group}' AND type = 'system.owner_transferred'");
            archived += (await StateAsync(group)).Owner == Guid.Empty ? 1 : 0;
        }

        // Otherwise the test did not see the races.
        Assert.True(transfers > 0 && archived is > 0 and < 20, $"{transfers} transfers, {archived} archived");
    }

    /// <summary>
    /// Both requests read the group as it is now, and then get the lock in this order. The second one starts when the first
    /// one waits, and PostgreSQL serves those who wait for a row one after the other.
    /// </summary>
    private async Task<(HttpStatusCode First, HttpStatusCode Second)> InOrderAsync(
        Guid group, Func<Task<HttpStatusCode>> first, Func<Task<HttpStatusCode>> second)
    {
        await using var held = await HeldConversation.LockAsync(cluster, group);
        var one = first();
        await cluster.WaitForTransactionsAsync(1);
        var two = second();
        await cluster.WaitForTransactionsAsync(2);
        await held.ReleaseAsync();
        return (await one, await two);
    }

    /// <summary>The last seq, and the owner or nobody.</summary>
    private async Task<(long LastSeq, Guid Owner)> StateAsync(Guid group) => (
        await cluster.LastSeqAsync(group),
        await cluster.QueryAsync<Guid?>($"""
            SELECT user_id FROM messaging.conversation_members
             WHERE conversation_id = '{group}' AND role = 'owner' AND left_at_seq IS NULL
            """) ?? Guid.Empty);

    private async Task<HttpStatusCode> ChangeAsync(User actor, Guid group, User person, string role)
    {
        using var response = await cluster.ChangeRoleAsync(actor, group, person.Id, role, _api);
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> RemoveAsync(User actor, Guid group, User person)
    {
        using var response = await cluster.RemoveAsync(actor, group, person.Id, _api);
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> AddAsync(User actor, Guid group, User person)
    {
        using var response = await cluster.AddAsync(actor, group, [person.Id], api: _api);
        return response.StatusCode;
    }
}
