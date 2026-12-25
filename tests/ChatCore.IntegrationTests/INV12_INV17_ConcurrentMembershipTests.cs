using System.Net;
using ChatCore.Platform.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>
/// Members change while messages are sent and members change (INV-10, INV-12, INV-13, INV-16, INV-17, INV-22). The tests
/// with rounds look for races that nobody thought of; those that hold the lock force one certain order every time.
/// </summary>
public sealed class INV12_INV17_ConcurrentMembershipTests(Cluster cluster) : IClassFixture<Cluster>, IAsyncLifetime
{
    private const int Rounds = 20;
    private RoleHost _api = null!;

    public ValueTask InitializeAsync()
    {
        // Enough connections for transactions that are really open at the same time.
        _api = cluster.Start("api", cluster.ConnectionStringWithPool(40));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task INV12_a_sender_who_is_being_removed_stores_nothing_after_the_removal()
    {
        var (accepted, refused) = (0, 0);
        for (var round = 0; round < Rounds; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());
            var group = await cluster.CreateGroupAsync(alice, bob);

            // The removal starts in the middle of the messages.
            var before = Enumerable.Range(0, 10).Select(_ => SendAsync(bob, group)).ToArray();
            var removal = RemoveAsync(alice, group, bob);
            var after = Enumerable.Range(0, 10).Select(_ => SendAsync(bob, group)).ToArray();
            var sent = await Task.WhenAll([.. before, .. after]);

            Assert.Equal(HttpStatusCode.NoContent, await removal);
            var leftAt = await cluster.QueryAsync<long>(
                $"SELECT left_at_seq FROM messaging.conversation_members WHERE conversation_id = '{group}' AND user_id = '{bob.Id}'");
            var stored = sent.Where(answer => answer.Status == HttpStatusCode.Created).ToArray();
            Assert.All(stored, answer => Assert.InRange(answer.Seq, 2, leftAt - 1));
            Assert.All(sent.Except(stored), answer => Assert.Equal(HttpStatusCode.NotFound, answer.Status));
            // Nothing that was acknowledged is missing, nothing that was refused is stored, for both of them.
            Assert.Equal(stored.Length + 2, await cluster.LastSeqAsync(group));
            Assert.Equal(leftAt, await cluster.LastSeqAsync(group));
            Assert.Equal(Enumerable.Range(1, (int)leftAt).Select(seq => (long)seq), await cluster.ReadableSeqsAsync(bob, group));
            await cluster.AssertConsistentAsync(group);
            (accepted, refused) = (accepted + stored.Length, refused + sent.Length - stored.Length);
        }

        // Otherwise the test did not see the race.
        Assert.True(accepted > 0 && refused > 0, $"{accepted} accepted, {refused} refused");
    }

    [Fact]
    public async Task INV12_a_message_that_waits_for_the_removal_is_refused()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await using var held = await HeldConversation.LockAsync(cluster, group);
        var removal = RemoveAsync(alice, group, bob);
        await held.WaitForWaitingAsync();
        // Bob is still a member when this request starts, and queues behind the removal.
        var message = SendAsync(bob, group);
        await WaitForTransactionsAsync(2);

        await held.ReleaseAsync();

        Assert.Equal(HttpStatusCode.NoContent, await removal);
        Assert.Equal(HttpStatusCode.NotFound, (await message).Status);
        Assert.Equal(2, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData(2, 40)]
    [InlineData(15, 10)]
    public async Task INV22_adding_the_same_person_at_the_same_time_adds_them_once(int copies, int rounds)
    {
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice);
        for (var round = 1; round <= rounds; round++)
        {
            var bob = User.Create();

            var answers = await Task.WhenAll(Enumerable.Range(0, copies).Select(_ => AddAsync(alice, group, bob.Id)));

            Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
            Assert.Single(answers, answer => answer.Added.SequenceEqual([bob.Id]));
            Assert.Equal(copies - 1, answers.Count(answer => answer.Added.Length == 0));
            Assert.Equal(1 + round, await cluster.LastSeqAsync(group));
        }

        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task INV22_the_message_names_only_those_who_were_really_added()
    {
        for (var round = 0; round < Rounds; round++)
        {
            var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
            var group = await cluster.CreateGroupAsync(alice);

            var answers = await Task.WhenAll(
                AddAsync(alice, group, bob.Id, carol.Id), AddAsync(alice, group, carol.Id, dave.Id), AddAsync(alice, group, dave.Id, bob.Id));

            Assert.Equal(
                new[] { bob.Id, carol.Id, dave.Id }.Order(), answers.SelectMany(answer => answer.Added).Order());
            Assert.Equal(
                answers.Where(answer => answer.Added.Length > 0).Select(answer => string.Join(',', answer.Added)).Order(),
                (await cluster.HistoryAsync(alice, group)).Skip(1)
                    .Select(message => string.Join(',', Groups.Ids(message.GetProperty("content")[0].GetProperty("target_ids")))).Order());
            await cluster.AssertConsistentAsync(group);
        }
    }

    [Fact]
    public async Task Requests_with_one_key_at_the_same_time_add_once_also_into_the_last_free_place()
    {
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice, [.. Enumerable.Range(0, 498).Select(_ => User.Create())]);
        for (var round = 0; round < 10; round++)
        {
            var bob = User.Create();
            var key = Cluster.NewId().ToString();

            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AddWithKeyAsync(alice, group, key, bob.Id)));

            // Never "the group is full" because of the own request.
            Assert.Contains(answers, answer => answer.Status == HttpStatusCode.OK);
            Assert.All(answers, answer => Assert.True(
                answer.Status is HttpStatusCode.Conflict || answer.Added.SequenceEqual([bob.Id]), $"{answer.Status}"));
            using var remove = await cluster.RemoveAsync(alice, group, bob.Id, _api);
        }

        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Request_that_finds_the_last_place_taken_by_its_own_twin_gets_the_answer_of_the_twin()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, [.. Enumerable.Range(0, 498).Select(_ => User.Create())]);
        var people = new[] { bob.Id, User.Create().Id };
        var last = User.Create();
        await cluster.RemovedAsync(alice, group, await SomeMemberAsync(group));
        var key = Cluster.NewId().ToString();
        // After the first look for an earlier answer and before the members are read, the twin is carried out.
        var limiter = new InterruptingLimiter(async () =>
        {
            Assert.Equal(people, (await AddWithKeyAsync(alice, group, key, people)).Added);
            await cluster.RemovedAsync(alice, group, bob);
            await cluster.AddedAsync(alice, group, last); // Full again, and bob is outside.
        });
        await using var api = cluster.Start("api", services => services.AddSingleton<IRateLimiter>(limiter));

        using var response = await cluster.AddAsync(alice, group, people, key, api);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(people, Groups.Ids((await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("added")));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task BR005_somebody_who_leaves_a_full_group_meanwhile_can_be_added()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(
            alice, [bob, .. Enumerable.Range(0, 498).Select(_ => User.Create())]);
        await using var held = await HeldConversation.LockAsync(cluster, group);
        // The request stops between reading the size of the group and reading its members.
        await held.ExecuteAsync("LOCK TABLE messaging.conversation_members IN ACCESS EXCLUSIVE MODE");
        var addition = AddAsync(alice, group, bob.Id);
        await held.WaitForWaitingAsync();
        await held.ExecuteAsync($"""
            UPDATE messaging.conversations SET member_count = 499 WHERE id = '{group}';
            UPDATE messaging.conversation_members SET left_at_seq = 1 WHERE conversation_id = '{group}' AND user_id = '{bob.Id}';
            """);

        await held.ReleaseAsync();

        var (status, added) = await addition;
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal([bob.Id], added);
    }

    [Fact]
    public async Task BR005_two_people_never_get_the_same_last_place()
    {
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice, [.. Enumerable.Range(0, 498).Select(_ => User.Create())]);
        for (var round = 0; round < Rounds; round++)
        {
            var people = Enumerable.Range(0, 4).Select(_ => User.Create()).ToArray();

            var answers = await Task.WhenAll(people.Select(person => AddAsync(alice, group, person.Id)));

            var added = Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK).Added;
            Assert.Equal(3, answers.Count(answer => answer.Status == HttpStatusCode.UnprocessableEntity));
            Assert.Equal(500, await cluster.QueryAsync<int>($"SELECT member_count FROM messaging.conversations WHERE id = '{group}'"));
            using var remove = await cluster.RemoveAsync(alice, group, added[0], _api);
        }

        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task INV22_being_removed_while_leaving_ends_the_membership_once()
    {
        var types = new HashSet<string>();
        for (var round = 0; round < Rounds * 2; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());
            var group = await cluster.CreateGroupAsync(alice, bob);
            Task<HttpStatusCode> Leave() => RemoveAsync(bob, group, bob);
            Task<HttpStatusCode> Remove() => RemoveAsync(alice, group, bob);

            // Each of them starts first in half of the rounds.
            var statuses = await Task.WhenAll(round % 2 == 0 ? [Leave(), Remove()] : (Task<HttpStatusCode>[])[Remove(), Leave()]);

            // Both wanted the same, and it is so.
            Assert.All(statuses, status => Assert.Equal(HttpStatusCode.NoContent, status));
            var history = await cluster.HistoryAsync(alice, group);
            Assert.Equal(2, history.Length);
            var type = history[1].GetProperty("type").GetString()!;
            types.Add(type);
            Assert.Equal(1, await cluster.CountAsync(
                $"platform.outbox_events WHERE aggregate_id = '{group}' AND type LIKE '%member.removed%'"));
            Assert.Equal(
                type == "system.member_removed" ? 1 : 0,
                await cluster.CountAsync($"platform.audit_logs WHERE target_id = '{bob.Id}'"));
            await cluster.AssertConsistentAsync(group);
        }

        Assert.Equal(2, types.Count);
    }

    [Fact]
    public async Task INV16_somebody_who_becomes_the_owner_meanwhile_does_not_leave()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await using var held = await HeldConversation.LockAsync(cluster, group);
        // Bob is a member when the request starts; the transfer (STORY-0204) commits while it waits.
        var leaving = RemoveAsync(bob, group, bob);
        await held.WaitForWaitingAsync();
        await held.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET role = CASE WHEN user_id = '{bob.Id}' THEN 'owner' ELSE 'member' END
             WHERE conversation_id = '{group}'
            """);

        await held.ReleaseAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, await leaving);
        Assert.Equal(1, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task BR006_somebody_who_loses_the_role_meanwhile_changes_nothing()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        var roleOfBob = $"UPDATE messaging.conversation_members SET role = '{{0}}' WHERE conversation_id = '{group}' AND user_id = '{bob.Id}'";
        await cluster.ExecuteAsync(roleOfBob.Replace("{0}", "admin", StringComparison.Ordinal));
        await using var held = await HeldConversation.LockAsync(cluster, group);
        var removal = RemoveAsync(bob, group, carol);
        var addition = AddAsync(bob, group, User.Create().Id);
        await WaitForTransactionsAsync(2);
        await held.ExecuteAsync(roleOfBob.Replace("{0}", "member", StringComparison.Ordinal));

        await held.ReleaseAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await removal);
        Assert.Equal(HttpStatusCode.Forbidden, (await addition).Status);
        Assert.Equal(1, await cluster.LastSeqAsync(group));
    }

    [Fact]
    public async Task BR008_history_inbox_and_realtime_agree_while_somebody_comes_and_goes()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
            var group = await cluster.CreateGroupAsync(alice, bob, carol);
            await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
            await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);
            using var stop = new CancellationTokenSource();
            var sending = Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
            {
                while (!stop.IsCancellationRequested)
                {
                    Assert.Equal(HttpStatusCode.Created, (await SendAsync(alice, group)).Status);
                }
            }));

            for (var turn = 0; turn < 4; turn++)
            {
                Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(alice, group, bob));
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Assert.Single((await AddAsync(alice, group, bob.Id)).Added);
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            Assert.Equal(HttpStatusCode.NoContent, await RemoveAsync(alice, group, bob));
            await stop.CancelAsync();
            await sending;

            // Who bob was when, from the messages that everyone sees.
            var readable = new HashSet<long>();
            var isMember = true;
            foreach (var message in await cluster.HistoryAsync(carol, group))
            {
                var type = message.GetProperty("type").GetString();
                isMember |= type == "system.member_added";
                if (isMember)
                {
                    readable.Add(message.GetProperty("seq").GetInt64());
                }

                isMember &= type != "system.member_removed";
            }

            var last = await cluster.LastSeqAsync(group);
            Assert.True(readable.Count < last, "Nothing was sent while bob was outside.");
            // Carol is on the same gateway: when she has the last message, everything for bob has been sent as well.
            await ReceiveUntilAsync(ofCarol, last);
            var received = (await ofBob.DrainAsync())
                .Where(frame => frame.GetProperty("type").GetString() == "message.new")
                .Select(frame => frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64());
            Assert.Empty(received.Except(readable));

            var me = (await cluster.InboxItemAsync(bob, group)).GetProperty("me");
            var (joined, left) = (me.GetProperty("joined_at_seq").GetInt64(), me.GetProperty("left_at_seq").GetInt64());
            var history = await cluster.ReadableSeqsAsync(bob, group);
            Assert.Equal(Enumerable.Range((int)joined + 1, (int)(left - joined)).Select(seq => (long)seq), history);
            Assert.Empty(history.Except(readable));
            await cluster.AssertConsistentAsync(group);
        }
    }

    [Fact]
    public async Task INV17_everything_at_once_leaves_a_consistent_group()
    {
        for (var round = 0; round < 10; round++)
        {
            var alice = User.Create();
            var people = Enumerable.Range(0, 5).Select(_ => User.Create()).ToArray();
            var group = await cluster.CreateGroupAsync(alice, people[..3]);

            await Task.WhenAll(Enumerable.Range(0, 30).Select(index =>
            {
                var person = people[index % people.Length];
                return (index % 6) switch
                {
                    0 => RemoveAsync(alice, group, person),
                    1 => RemoveAsync(person, group, person),
                    2 or 3 => (Task)AddAsync(alice, group, person.Id, people[(index + 1) % people.Length].Id),
                    _ => SendAsync(person, group),
                };
            }));

            Assert.True(await cluster.QueryAsync<long>(
                $"SELECT membership_version FROM messaging.conversations WHERE id = '{group}'") > 3, "The members hardly changed.");
            await cluster.AssertConsistentAsync(group);
        }
    }

    /// <summary>Requests that queue behind another waiting one are blocked by that one, so all of them are counted.</summary>
    private async Task WaitForTransactionsAsync(int count)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (await cluster.CountAsync(
                "pg_stat_activity WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0") >= count)
            {
                return;
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Fail("The requests do not wait.");
    }

    private async Task<User> SomeMemberAsync(Guid group) => new(
        await cluster.QueryAsync<Guid>(
            $"SELECT user_id FROM messaging.conversation_members WHERE conversation_id = '{group}' AND role = 'member' LIMIT 1"),
        Cluster.NewId());

    private static async Task ReceiveUntilAsync(RealtimeClient client, long seq)
    {
        var received = new HashSet<long>();
        while (!received.Contains(seq))
        {
            received.Add((await client.ReceiveAsync()).GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64());
        }

        await client.DrainAsync();
    }

    private async Task<HttpStatusCode> RemoveAsync(User actor, Guid group, User person)
    {
        using var response = await cluster.RemoveAsync(actor, group, person.Id, _api);
        return response.StatusCode;
    }

    private async Task<(HttpStatusCode Status, long Seq)> SendAsync(User sender, Guid group)
    {
        using var response = await cluster.SendContentAsync(sender, group, Cluster.TextBody("x"), _api);
        return (response.StatusCode, response.StatusCode is HttpStatusCode.Created
            ? (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("seq").GetInt64()
            : 0);
    }

    private Task<(HttpStatusCode Status, Guid[] Added)> AddAsync(User actor, Guid group, params Guid[] people) =>
        AddWithKeyAsync(actor, group, null, people);

    private async Task<(HttpStatusCode Status, Guid[] Added)> AddWithKeyAsync(
        User actor, Guid group, string? key, params Guid[] people)
    {
        using var response = await cluster.AddAsync(actor, group, people, key, _api);
        return (response.StatusCode, response.StatusCode is HttpStatusCode.OK
            ? Groups.Ids((await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("added"))
            : []);
    }

    private sealed class InterruptingLimiter(Func<Task> interruption) : IRateLimiter
    {
        public async ValueTask<RateLimitDecision> AcquireAsync(
            IReadOnlyList<RateLimitKey> keys, CancellationToken cancellationToken)
        {
            await interruption();
            return default;
        }

        public ValueTask ReturnAsync(RateLimitKey key, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
