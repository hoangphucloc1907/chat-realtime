using System.Net;
using System.Text.Json;
using ChatCore.Identity.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-024, FR-025, BR-008: the list of current members with their names (flow F18).</summary>
public sealed class AT_FR024_ListMembers(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Every_member_sees_all_current_members_with_name_and_role()
    {
        var people = InOrder(3);
        var (alice, bob, carol) = (people[0], people[1], people[2]);
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await cluster.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET role = 'admin' WHERE conversation_id = '{group}' AND user_id = '{bob.Id}'");

        foreach (var reader in new[] { alice, bob, carol })
        {
            var members = await cluster.MembersAsync(reader, group);

            Assert.Equal([(alice.Id, "owner"), (bob.Id, "admin"), (carol.Id, "member")], members.Select(Groups.IdAndRole));
        }

        var ofBob = (await cluster.MembersAsync(alice, group))[1];
        Assert.Equal(bob.Username, ofBob.GetProperty("user").GetProperty("username").GetString());
        Assert.StartsWith("Person ", ofBob.GetProperty("user").GetProperty("display_name").GetString());
        Assert.Equal("user", ofBob.GetProperty("member_type").GetString());
        Assert.Equal(JsonValueKind.Null, ofBob.GetProperty("left_at").ValueKind);
        Assert.InRange(
            TimeProvider.System.GetUtcNow() - ofBob.GetProperty("joined_at").GetDateTimeOffset(),
            TimeSpan.FromMinutes(-1),
            TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task Both_people_of_a_direct_conversation_are_listed()
    {
        var people = InOrder(2);
        var (alice, bob) = (people[0], people[1]);
        using var opened = await cluster.CallAsync(
            HttpMethod.Post, "/v1/conversations/direct", alice, new { user_id = bob.Id });
        var conversation = (await FLOW_F02_SendAcrossGateways.ReadAsync(opened)).GetProperty("id").GetGuid();

        var members = await cluster.MembersAsync(bob, conversation);

        Assert.Equal([(alice.Id, "member"), (bob.Id, "member")], members.Select(Groups.IdAndRole));
    }

    [Fact]
    public async Task People_who_left_are_not_listed_and_get_404_like_outsiders()
    {
        var (alice, bob, carol, outsider) = (User.Create(), User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        var path = $"/v1/conversations/{group}/members";
        using var first = await cluster.GetAsync(bob, $"{path}?limit=1");
        var cursor = (await FLOW_F02_SendAcrossGateways.ReadAsync(first)).GetProperty("next_cursor").GetString();
        await cluster.RemovedAsync(alice, group, bob);
        await cluster.RemovedAsync(carol, group, carol);

        Assert.Equal([(alice.Id, "owner")], (await cluster.MembersAsync(alice, group)).Select(Groups.IdAndRole));
        using var byRemoved = await cluster.GetAsync(bob, path);
        using var withOldCursor = await cluster.GetAsync(bob, $"{path}?cursor={cursor}");
        using var byLeaver = await cluster.GetAsync(carol, path);
        using var byOutsider = await cluster.GetAsync(outsider, path);
        using var ofNothing = await cluster.GetAsync(alice, $"/v1/conversations/{Cluster.NewId()}/members");
        foreach (var response in new[] { byRemoved, withOldCursor, byLeaver, byOutsider, ofNothing })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var byNobody = await cluster.GetAsync(null, path);
        Assert.Equal(HttpStatusCode.Unauthorized, byNobody.StatusCode);

        await cluster.AddedAsync(alice, group, bob);
        Assert.Equal(2, (await cluster.MembersAsync(bob, group)).Length);
    }

    [Fact]
    public async Task Nobody_reads_the_members_from_another_workspace()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await cluster.ExecuteAsync($"UPDATE messaging.conversations SET workspace_id = '{Cluster.NewId()}' WHERE id = '{group}'");

        using var response = await cluster.GetAsync(alice, $"/v1/conversations/{group}/members");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)] // Exactly all of them: no empty page follows.
    public async Task Pages_of_any_size_visit_every_member_once(int limit)
    {
        var alice = User.Create();
        var others = Enumerable.Range(0, 6).Select(_ => User.Create()).ToArray();
        var group = await cluster.CreateGroupAsync(alice, others);

        var pages = await cluster.MemberPagesAsync(alice, group, limit);

        Assert.All(pages, page => Assert.InRange(page.Length, 1, limit));
        Assert.Equal((7 + limit - 1) / limit, pages.Count);
        Assert.Equal(
            others.Append(alice).Select(person => person.Id).Order(),
            pages.SelectMany(page => page).Select(member => Groups.IdAndRole(member).Id).Order());
    }

    [Fact]
    public async Task Who_stays_is_visited_once_while_others_come_and_go_between_the_pages()
    {
        var people = InOrder(6);
        var (alice, others) = (people[0], people[1..]);
        var group = await cluster.CreateGroupAsync(alice, others);
        var turn = 0;

        var pages = await cluster.MemberPagesAsync(alice, group, 2, async () =>
        {
            // The last one of the first page, to which the cursor points, goes, and comes back with a later joined_at.
            await (turn++ switch
            {
                0 => cluster.RemovedAsync(alice, group, others[0]),
                1 => cluster.AddedAsync(alice, group, others[0]),
                _ => Task.CompletedTask,
            });
        });

        var visited = pages.SelectMany(page => page).Select(member => Groups.IdAndRole(member).Id).ToArray();
        Assert.Equal(visited.Distinct(), visited);
        Assert.Empty(others[1..].Append(alice).Select(person => person.Id).Except(visited));
    }

    [Fact]
    public async Task A_page_after_which_nobody_is_left_is_empty_and_not_404()
    {
        var people = InOrder(2);
        var (alice, bob) = (people[0], people[1]);
        var group = await cluster.CreateGroupAsync(alice, bob);

        var pages = await cluster.MemberPagesAsync(alice, group, 1, () => cluster.RemovedAsync(alice, group, bob));

        Assert.Equal([1, 0], pages.Select(page => page.Length));
    }

    [Fact]
    public async Task Limit_and_cursor_are_checked()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        var other = await cluster.CreateGroupAsync(alice, bob);
        using var first = await cluster.GetAsync(alice, $"/v1/conversations/{group}/members?limit=1");
        var cursor = (await FLOW_F02_SendAcrossGateways.ReadAsync(first)).GetProperty("next_cursor").GetString();

        foreach (var (reader, conversation, query) in new[]
        {
            (alice, group, "limit=0"), (alice, group, "limit=101"), (alice, group, "cursor=x"),
            (alice, group, $"cursor={cursor}x"), (bob, group, $"cursor={cursor}"), (alice, other, $"cursor={cursor}"),
        })
        {
            using var response = await cluster.GetAsync(reader, $"/v1/conversations/{conversation}/members?{query}");
            Assert.True(HttpStatusCode.BadRequest == response.StatusCode, $"{query}: {response.StatusCode}");
        }
    }

    [Fact]
    public async Task Somebody_without_an_account_any_more_is_a_deleted_user_and_a_suspension_is_not_told()
    {
        var people = InOrder(4);
        var (alice, bob, carol, dave) = (people[0], people[1], people[2], people[3]);
        var group = await cluster.CreateGroupAsync(alice, bob, carol, dave);
        await cluster.SetStatusAsync(bob, "deleted");
        await cluster.SetStatusAsync(carol, "locked");
        await cluster.ExecuteAsync($"DELETE FROM identity.users WHERE id = '{dave.Id}'");

        var users = (await cluster.MembersAsync(alice, group)).Select(member => member.GetProperty("user")).ToArray();

        Assert.Equal([false, true, false, true], users.Select(user => user.GetProperty("deleted").GetBoolean()));
        Assert.Equal("Deleted user", users[1].GetProperty("display_name").GetString());
        Assert.Equal(carol.Username, users[2].GetProperty("username").GetString());
        Assert.Equal((dave.Id, "Deleted user"), (users[3].GetProperty("id").GetGuid(), users[3].GetProperty("display_name").GetString()));
    }

    [Fact]
    public async Task Names_of_a_page_come_with_one_question_and_while_nothing_is_locked()
    {
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice, [.. Enumerable.Range(0, 5).Select(_ => User.Create())]);
        var questions = 0;
        await using var api = cluster.Start("api", services => services.AddSingleton<IUserDirectory>(
            new InterruptedDirectory(cluster.Api.Services.GetRequiredService<IUserDirectory>(), () =>
            {
                questions++;
                // Fails at once if any transaction has read the members and is still open.
                return cluster.ExecuteAsync("BEGIN; LOCK TABLE messaging.conversation_members IN ACCESS EXCLUSIVE MODE NOWAIT; COMMIT");
            })));

        using var response = await cluster.GetAsync(alice, $"/v1/conversations/{group}/members?limit=4", api);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(4, (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items").GetArrayLength());
        Assert.Equal(1, questions);
    }

    [Fact]
    public async Task Reading_the_members_counts_like_a_sync()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:SyncPerUser:Permits", "1"), ("RateLimits:SyncPerUser:Seconds", "3600"));
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice);

        using var first = await cluster.GetAsync(alice, $"/v1/conversations/{group}/members", api);
        using var second = await cluster.GetAsync(alice, $"/v1/conversations/{group}/members", api);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    /// <summary>In the order of the list: people of the same millisecond have IDs in any order.</summary>
    private static User[] InOrder(int count) =>
        [.. Enumerable.Range(0, count).Select(_ => User.Create()).OrderBy(person => person.Id)];
}
