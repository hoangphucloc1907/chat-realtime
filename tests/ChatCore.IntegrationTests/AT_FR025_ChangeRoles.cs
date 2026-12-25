using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-025, BR-006, BR-007: admins and the transfer of the ownership (flow F18).</summary>
public sealed class AT_FR025_ChangeRoles(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_the_owner_promotes_and_demotes_the_role_changes_at_once_and_everyone_sees_a_message()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);

        using var promoted = await cluster.ChangeRoleAsync(alice, group, bob.Id, "admin");
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        var member = await FLOW_F02_SendAcrossGateways.ReadAsync(promoted);
        Assert.Equal((bob.Id, "admin"), Groups.IdAndRole(member));
        Assert.Equal(bob.Username, member.GetProperty("user").GetProperty("username").GetString());
        await cluster.AddedAsync(bob, group, User.Create()); // Seq 3: the rights are there.

        await cluster.RoleChangedAsync(alice, group, bob, "member"); // 4
        using var add = await cluster.AddAsync(bob, group, [User.Create().Id]);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);

        var history = await cluster.HistoryAsync(carol, group);
        Assert.Equal(4, history.Length);
        foreach (var (message, role) in new[] { (history[1], "admin"), (history[3], "member") })
        {
            Assert.Equal("system.role_changed", message.GetProperty("type").GetString());
            var block = message.GetProperty("content")[0];
            Assert.Equal("role_changed", block.GetProperty("event").GetString());
            Assert.Equal(alice.Id, block.GetProperty("actor_id").GetGuid());
            Assert.Equal([bob.Id], Groups.Ids(block.GetProperty("target_ids")));
            Assert.Equal(role, block.GetProperty("data").GetProperty("role").GetString());
        }

        Assert.Equal("A person is now an admin of the group", history[1].GetProperty("fallback").GetString());
        Assert.Equal("A person is no longer an admin of the group", history[3].GetProperty("fallback").GetString());
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task Given_the_owner_transfers_the_ownership_they_become_an_admin_and_can_leave(string roleBefore)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        if (roleBefore == "admin")
        {
            await cluster.RoleChangedAsync(alice, group, bob, "admin");
        }

        await cluster.RoleChangedAsync(alice, group, bob, "owner");

        var roles = (await cluster.MembersAsync(carol, group)).Select(Groups.IdAndRole).ToDictionary();
        Assert.Equal(("admin", "owner", "member"), (roles[alice.Id], roles[bob.Id], roles[carol.Id]));
        var message = (await cluster.HistoryAsync(carol, group))[^1];
        Assert.Equal("system.owner_transferred", message.GetProperty("type").GetString());
        Assert.Equal("The ownership of the group was transferred", message.GetProperty("fallback").GetString());
        var block = message.GetProperty("content")[0];
        Assert.Equal(alice.Id, block.GetProperty("actor_id").GetGuid());
        Assert.Equal([bob.Id], Groups.Ids(block.GetProperty("target_ids")));
        await cluster.AssertConsistentAsync(group);

        using var again = await cluster.ChangeRoleAsync(alice, group, carol.Id, "admin");
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        await cluster.RemovedAsync(alice, group, alice);
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task The_people_concerned_get_their_new_state_on_every_device_and_it_is_the_one_after_a_reload()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await using var ofAlice = await RealtimeClient.ConnectAsync(cluster.Gateway1, alice);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var phoneOfBob = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob.OnAnotherDevice());
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);

        await cluster.RoleChangedAsync(alice, group, bob, "admin"); // 2
        foreach (var socket in new[] { ofBob, phoneOfBob })
        {
            await AssertSameAfterReloadAsync(socket, bob, "admin", 2);
        }

        await ofAlice.ReceiveAsync(2, 2);
        Assert.Empty(await ofAlice.DrainAsync()); // The role of the owner has not changed.

        await cluster.RoleChangedAsync(alice, group, bob, "owner"); // 3
        await AssertSameAfterReloadAsync(ofAlice, alice, "admin", 3);
        foreach (var socket in new[] { ofBob, phoneOfBob })
        {
            await AssertSameAfterReloadAsync(socket, bob, "owner", 3);
        }

        // Everyone else learns it from the system messages alone.
        await ofCarol.ReceiveAsync(2, 3);
        Assert.Empty(await ofCarol.DrainAsync());

        async Task AssertSameAfterReloadAsync(RealtimeClient socket, User person, string role, long seq)
        {
            var changed = (await socket.ReceiveAsync(seq, seq, "role_changed")).Change!.Value;
            var reloaded = await cluster.InboxItemAsync(person, group);
            Assert.Equal(role, reloaded.GetProperty("me").GetProperty("role").GetString());
            Assert.True(JsonElement.DeepEquals(reloaded, changed.GetProperty("conversation")), changed.GetRawText());
        }
    }

    [Theory]
    // BR-006: each operation of the matrix that exists, for owner, admin and member.
    [InlineData("send", 201, 201, 201)]
    [InlineData("add", 200, 200, 403)]
    [InlineData("remove a member", 204, 204, 403)]
    [InlineData("remove an admin", 204, 403, 403)]
    [InlineData("promote", 200, 403, 403)]
    [InlineData("demote", 200, 403, 403)]
    [InlineData("transfer", 200, 403, 403)]
    [InlineData("leave", 422, 204, 204)]
    public async Task BR006_every_cell_of_the_permission_matrix(string operation, int owner, int admin, int member)
    {
        foreach (var (role, expected) in new[] { ("owner", owner), ("admin", admin), ("member", member) })
        {
            var (alice, bob, otherAdmin, otherMember) = (User.Create(), User.Create(), User.Create(), User.Create());
            var group = await cluster.CreateGroupAsync(alice, bob, otherAdmin, otherMember);
            await cluster.RoleChangedAsync(alice, group, otherAdmin, "admin");
            if (role == "admin")
            {
                await cluster.RoleChangedAsync(alice, group, bob, "admin");
            }

            var actor = role == "owner" ? alice : bob;
            var before = await cluster.LastSeqAsync(group);
            using var response = await (operation switch
            {
                "send" => cluster.SendAsync(actor, group, "x"),
                "add" => cluster.AddAsync(actor, group, [User.Create().Id]),
                "remove a member" => cluster.RemoveAsync(actor, group, otherMember.Id),
                "remove an admin" => cluster.RemoveAsync(actor, group, otherAdmin.Id),
                "promote" => cluster.ChangeRoleAsync(actor, group, otherMember.Id, "admin"),
                "demote" => cluster.ChangeRoleAsync(actor, group, otherAdmin.Id, "member"),
                "transfer" => cluster.ChangeRoleAsync(actor, group, otherMember.Id, "owner"),
                _ => cluster.RemoveAsync(actor, group, actor.Id),
            });

            Assert.True(expected == (int)response.StatusCode, $"{role}: {(int)response.StatusCode} instead of {expected}");
            Assert.Equal(before + (expected < 300 ? 1 : 0), await cluster.LastSeqAsync(group));
            await cluster.AssertConsistentAsync(group);
        }
    }

    [Theory]
    [InlineData("admin", "owner", "admin")]
    [InlineData("admin", "owner", "member")]
    [InlineData("admin", "admin", "owner")]
    [InlineData("admin", "self", "owner")]
    [InlineData("admin", "self", "member")]
    [InlineData("member", "self", "admin")]
    [InlineData("member", "self", "owner")]
    [InlineData("member", "owner", "member")]
    [InlineData("member", "owner", "owner")]
    public async Task Nobody_but_the_owner_changes_a_role_not_even_their_own(string actorRole, string target, string role)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await cluster.RoleChangedAsync(alice, group, carol, "admin");
        if (actorRole == "admin")
        {
            await cluster.RoleChangedAsync(alice, group, bob, "admin");
        }

        var before = await cluster.MembersAsync(alice, group);
        var person = target switch { "owner" => alice, "admin" => carol, _ => bob };
        using var response = await cluster.ChangeRoleAsync(bob, group, person.Id, role);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("group.role_required", await response.CodeAsync());
        Assert.Equal(before.Select(Groups.IdAndRole), (await cluster.MembersAsync(alice, group)).Select(Groups.IdAndRole));
    }

    [Fact]
    public async Task BR007_the_owner_gives_up_the_role_only_by_transferring_it()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        foreach (var role in new[] { "admin", "member" })
        {
            using var response = await cluster.ChangeRoleAsync(alice, group, alice.Id, role);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("group.owner_must_transfer", await response.CodeAsync());
        }

        Assert.Equal(1, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Repeating_a_change_gives_the_same_answer_and_no_second_message()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        var answers = new List<string>();
        foreach (var role in new[] { "admin", "admin", "member", "member", "owner", "owner" })
        {
            // The second transfer comes from somebody who is not the owner any more, because of the first one.
            using var response = await cluster.ChangeRoleAsync(alice, group, bob.Id, role);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            answers.Add((await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetRawText());
        }

        Assert.Equal(answers[0], answers[1]);
        Assert.Equal(answers[2], answers[3]);
        Assert.Equal(answers[4], answers[5]);
        Assert.Equal(4, await cluster.LastSeqAsync(group));
        Assert.Equal(3, await cluster.CountAsync($"platform.audit_logs WHERE target_id = '{bob.Id}'"));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task People_without_access_get_404_and_nobody_who_is_not_a_member_gets_a_role()
    {
        var (alice, bob, carol, outsider) = (User.Create(), User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await cluster.RoleChangedAsync(alice, group, bob, "admin");
        await cluster.RemovedAsync(alice, group, bob);

        foreach (var role in new[] { "owner", "admin", "member" })
        {
            using var byOutsider = await cluster.ChangeRoleAsync(outsider, group, carol.Id, role);
            using var byFormer = await cluster.ChangeRoleAsync(bob, group, carol.Id, role);
            using var ofOutsider = await cluster.ChangeRoleAsync(alice, group, outsider.Id, role);
            using var ofFormer = await cluster.ChangeRoleAsync(alice, group, bob.Id, role);
            using var ofNoGroup = await cluster.ChangeRoleAsync(alice, Cluster.NewId(), carol.Id, role);
            foreach (var response in new[] { byOutsider, byFormer, ofOutsider, ofFormer, ofNoGroup })
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            using var byNobody = await cluster.ChangeRoleAsync(null, group, carol.Id, role);
            Assert.Equal(HttpStatusCode.Unauthorized, byNobody.StatusCode);
        }

        Assert.Equal(3, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData("locked")]
    [InlineData("pending_deletion")]
    [InlineData("deleted")]
    [InlineData(null)] // No row any more.
    public async Task Nobody_who_cannot_use_their_account_becomes_the_owner(string? status)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await (status is null
            ? cluster.ExecuteAsync($"DELETE FROM identity.users WHERE id = '{bob.Id}'")
            : cluster.SetStatusAsync(bob, status));

        using var refused = await cluster.ChangeRoleAsync(alice, group, bob.Id, "owner");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("group.cannot_be_owner", await refused.CodeAsync());
        Assert.Equal(1, await cluster.LastSeqAsync(group));
        // Admins can be changed by the owner at any time, so this is no trap.
        await cluster.RoleChangedAsync(alice, group, bob, "admin");
        await cluster.RoleChangedAsync(alice, group, bob, "member");
    }

    [Fact]
    public async Task INV15_a_direct_conversation_has_no_roles()
    {
        var (alice, bob) = (User.Create(), User.Create());
        using var opened = await cluster.CallAsync(
            HttpMethod.Post, "/v1/conversations/direct", alice, new { user_id = bob.Id });
        var direct = (await FLOW_F02_SendAcrossGateways.ReadAsync(opened)).GetProperty("id").GetGuid();

        foreach (var role in new[] { "owner", "admin", "member" })
        {
            using var response = await cluster.ChangeRoleAsync(alice, direct, bob.Id, role);
            Assert.Equal("conversation.not_a_group", await response.CodeAsync());
        }
    }

    [Theory]
    [InlineData("{}", "required")]
    [InlineData("""{"role": null}""", "required")]
    [InlineData("""{"role": "Owner"}""", "unknown")]
    [InlineData("""{"role": "king"}""", "unknown")]
    [InlineData("""{"role": 1}""", null)]
    public async Task Invalid_role_is_refused(string body, string? code)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/conversations/{group}/members/{bob.Id}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", alice.Token);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (code is not null)
        {
            var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
            Assert.Equal(("/role", code), (error.GetProperty("pointer").GetString(), error.GetProperty("code").GetString()));
        }
    }

    [Fact]
    public async Task FR095_changes_are_in_the_audit_log_and_every_changed_role_has_its_event()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        await cluster.RoleChangedAsync(alice, group, bob, "admin"); // 2
        await cluster.RoleChangedAsync(alice, group, bob, "member"); // 3
        await cluster.RoleChangedAsync(alice, group, bob, "owner"); // 4

        Assert.Equal(
            $"conversation.member.promoted {Rest()};conversation.member.demoted {Rest()};conversation.ownership.transferred {Rest()}",
            await cluster.QueryAsync<string>($"""
                SELECT string_agg(concat_ws(' ', action, actor_type, actor_id, target_type, target_id,
                                            metadata ->> 'conversation_id', (ip IS NOT NULL)::text), ';' ORDER BY id)
                  FROM platform.audit_logs WHERE target_id = '{bob.Id}'
                """));
        foreach (var (person, role, seq) in new[] { (bob, "admin", 2), (bob, "member", 3), (bob, "owner", 4), (alice, "admin", 4) })
        {
            var payload = JsonDocument.Parse((await cluster.QueryAsync<string>($"""
                SELECT payload::text FROM platform.outbox_events
                 WHERE aggregate_id = '{group}' AND type = '{MemberRoleChangedV1.EventType}'
                   AND payload ->> 'user_id' = '{person.Id}' AND payload ->> 'seq' = '{seq}'
                """))!).RootElement;
            Contract.Current.CheckRequest("MemberRoleChangedV1", payload);
            Assert.Equal(role, payload.GetProperty("role").GetString());
            Assert.Equal(alice.Id, payload.GetProperty("changed_by").GetGuid());
            Assert.Equal(seq, payload.GetProperty("membership_version").GetInt64());
        }

        string Rest() => $"user {alice.Id} user {bob.Id} {group} true";
    }

    [Theory]
    [InlineData("admin", "system.role_changed")]
    [InlineData("owner", "system.owner_transferred")]
    public async Task Writes_the_message_event_of_the_catalogue(string role, string type)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        await cluster.RoleChangedAsync(alice, group, bob, role);

        var message = JsonDocument.Parse((await cluster.QueryAsync<string>($"""
            SELECT payload::text FROM platform.outbox_events
             WHERE aggregate_id = '{group}' AND type = '{MessageCreatedV1.EventType}' AND payload ->> 'seq' = '2'
            """))!).RootElement;
        Contract.Current.CheckRequest("MessageCreatedV1", message);
        Assert.Equal(type, message.GetProperty("type").GetString());
        Assert.Equal(2, message.GetProperty("seq").GetInt64());
        Assert.Equal(2, message.GetProperty("membership_version").GetInt64());
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("owner")]
    public async Task BR013_the_message_is_read_for_the_actor_and_unread_for_everyone_else(string role)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        var before = await UnreadAsync(carol);

        await cluster.RoleChangedAsync(alice, group, bob, role);

        Assert.Equal(0, await UnreadAsync(alice));
        Assert.Equal(before + 1, await UnreadAsync(carol));

        async Task<long> UnreadAsync(User person) =>
            (await cluster.InboxItemAsync(person, group)).GetProperty("me").GetProperty("unread_count").GetInt64();
    }

    [Fact]
    public async Task Given_the_flag_is_off_only_the_ownership_can_be_given_away()
    {
        await using var api = cluster.Start("api", ("Features:conversations.change_roles", "false"));
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        using var promote = await cluster.ChangeRoleAsync(alice, group, bob.Id, "admin", api);
        using var transfer = await cluster.ChangeRoleAsync(alice, group, bob.Id, "owner", api);

        Assert.Equal(HttpStatusCode.NotFound, promote.StatusCode);
        Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);
    }

    [Fact]
    public async Task BR025_changing_roles_counts_like_sending()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:SendPerUser:Permits", "1"), ("RateLimits:SendPerUser:Seconds", "3600"));
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        using var first = await cluster.ChangeRoleAsync(alice, group, bob.Id, "admin", api);
        using var second = await cluster.ChangeRoleAsync(alice, group, bob.Id, "member", api);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task Identity_is_asked_before_the_group_is_locked_and_if_it_fails_nothing_has_changed()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        var identity = cluster.Api.Services.GetRequiredService<IUserDirectory>();
        await using var api = cluster.Start("api", services => services.AddSingleton<IUserDirectory>(new InterruptedDirectory(
            identity,
            () => cluster.ExecuteAsync("BEGIN; LOCK TABLE messaging.conversation_members IN ACCESS EXCLUSIVE MODE NOWAIT; COMMIT"))));
        await using var broken = cluster.Start("api", services => services.AddSingleton<IUserDirectory>(new InterruptedDirectory(
            identity, () => throw new InvalidOperationException("The test wants this to fail"))));

        // The contract does not promise a 500, so the usual client would complain.
        using var client = new HttpClient { BaseAddress = broken.Client.BaseAddress };
        using var failed = await cluster.CallAsync(
            HttpMethod.Patch, $"/v1/conversations/{group}/members/{bob.Id}", alice, new { role = "owner" }, client: client);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(1, await cluster.LastSeqAsync(group));
        using var changed = await cluster.ChangeRoleAsync(alice, group, bob.Id, "owner", api);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
    }

    [Fact]
    public async Task Nobody_can_send_the_system_types()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        foreach (var type in new[] { "role_changed", "owner_transferred" })
        {
            using var forged = await cluster.SendBodyAsync(alice, group, new
            {
                client_msg_id = Cluster.NewId(),
                type = $"system.{type}",
                content = new[] { new { type = "system", @event = type, actor_id = alice.Id, target_ids = new[] { bob.Id } } },
            });
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        }
    }
}
