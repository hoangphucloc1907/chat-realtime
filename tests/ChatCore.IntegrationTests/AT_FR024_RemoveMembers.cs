using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Contracts;

namespace ChatCore.IntegrationTests;

/// <summary>FR-024, BR-006, BR-007, BR-008: removing members and leaving a group (flow F18).</summary>
public sealed class AT_FR024_RemoveMembers(Cluster cluster) : IClassFixture<Cluster>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Given_somebody_is_removed_or_leaves_they_read_up_to_that_moment_and_no_further(bool leaves)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await cluster.SentAsync(alice, group, "before");

        await cluster.RemovedAsync(leaves ? bob : alice, group, bob);
        await cluster.SentAsync(alice, group, "after");

        var history = await cluster.HistoryAsync(bob, group);
        Assert.Equal([1, 2, 3], history.Select(message => message.GetProperty("seq").GetInt64()));
        Assert.Equal(leaves ? "system.member_left" : "system.member_removed", history[^1].GetProperty("type").GetString());
        var block = history[^1].GetProperty("content")[0];
        Assert.Equal((leaves ? bob : alice).Id, block.GetProperty("actor_id").GetGuid());
        if (leaves)
        {
            Assert.False(block.TryGetProperty("target_ids", out _));
        }
        else
        {
            Assert.Equal([bob.Id], Groups.Ids(block.GetProperty("target_ids")));
        }

        using var past = await cluster.GetAsync(bob, $"/v1/conversations/{group}/messages?after_seq=3");
        Assert.Empty((await FLOW_F02_SendAcrossGateways.ReadAsync(past)).GetProperty("items").EnumerateArray());

        var item = await cluster.InboxItemAsync(bob, group);
        Assert.Equal(3, item.GetProperty("me").GetProperty("left_at_seq").GetInt64());
        Assert.Equal(3, item.GetProperty("head").GetProperty("last_seq").GetInt64());
        Assert.Equal(3, item.GetProperty("last_message").GetProperty("seq").GetInt64());
        Assert.Equal(leaves ? 0 : 3, item.GetProperty("me").GetProperty("unread_count").GetInt64());

        using var send = await cluster.SendAsync(bob, group, "I am still here");
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal([1, 2, 3, 4], await cluster.ReadableSeqsAsync(carol, group));
        Assert.Equal(2, (await cluster.InboxItemAsync(carol, group)).GetProperty("member_count").GetInt32());
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connections_of_the_person_get_the_removal_and_nothing_after_it(bool leaves)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var phoneOfBob = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob.OnAnotherDevice());
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);

        await cluster.RemovedAsync(leaves ? bob : alice, group, bob);
        foreach (var socket in new[] { ofBob, phoneOfBob })
        {
            var frames = new[] { await socket.ReceiveAsync(), await socket.ReceiveAsync() }
                .ToDictionary(frame => frame.GetProperty("type").GetString()!, frame => frame.GetProperty("data"));
            Assert.Equal(2, frames["message.new"].GetProperty("message").GetProperty("seq").GetInt64());
            var changed = frames["membership.changed"];
            Assert.Equal("removed", changed.GetProperty("change").GetString());
            // Applying the event gives the same as reloading.
            var reloaded = await cluster.InboxItemAsync(bob, group);
            Assert.True(JsonElement.DeepEquals(reloaded, changed.GetProperty("conversation")), changed.GetRawText());
        }

        await cluster.SentAsync(alice, group, "secret");

        Assert.Equal(2, (await ofCarol.ReceiveAsync()).GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64());
        Assert.Equal(3, (await ofCarol.ReceiveAsync()).GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64());
        Assert.Empty(await ofBob.DrainAsync());
        Assert.Empty(await phoneOfBob.DrainAsync());
    }

    [Fact]
    public async Task BR008_added_again_the_messages_in_between_and_the_old_window_stay_unreadable()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await cluster.SentAsync(alice, group, "first window"); // 2
        await cluster.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET role = 'admin', muted_until = 'infinity' WHERE conversation_id = '{group}' AND user_id = '{bob.Id}'");
        await cluster.RemovedAsync(alice, group, bob); // 3
        await cluster.SentAsync(alice, group, "in between"); // 4
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        await cluster.AddedAsync(alice, group, bob); // 5
        await cluster.SentAsync(alice, group, "second window"); // 6

        Assert.Equal([5, 6], await cluster.ReadableSeqsAsync(bob, group));
        foreach (var query in new[] { "before_seq=5", "around_seq=4", "after_seq=0&limit=1" })
        {
            using var response = await cluster.GetAsync(bob, $"/v1/conversations/{group}/messages?{query}");
            var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            Assert.All(page.GetProperty("items").EnumerateArray(), item => Assert.True(item.GetProperty("seq").GetInt64() >= 5));
            Assert.False(page.GetProperty("has_more_before").GetBoolean());
        }

        var me = (await cluster.InboxItemAsync(bob, group)).GetProperty("me");
        Assert.Equal(4, me.GetProperty("joined_at_seq").GetInt64());
        Assert.Equal(JsonValueKind.Null, me.GetProperty("left_at_seq").ValueKind);
        Assert.Equal(2, me.GetProperty("unread_count").GetInt64());
        Assert.Equal("member", me.GetProperty("role").GetString()); // Rights have to be given again.
        Assert.Equal("infinity", me.GetProperty("muted_until").GetString()); // The person's own setting.
        var frames = new[] { await ofBob.ReceiveAsync(), await ofBob.ReceiveAsync(), await ofBob.ReceiveAsync() };
        Assert.Equal([5, 6], frames
            .Where(frame => frame.GetProperty("type").GetString() == "message.new")
            .Select(frame => frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64()).Order());
        await cluster.SentAsync(bob, group, "hello again");
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task BR007_the_owner_cannot_leave_before_transferring_the_ownership()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        using var refused = await cluster.RemoveAsync(alice, group, alice.Id);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("group.owner_must_transfer", await refused.CodeAsync());
        Assert.Equal(1, await cluster.LastSeqAsync(group));

        // As STORY-0204 will do it.
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET role = CASE WHEN user_id = '{bob.Id}' THEN 'owner' ELSE 'member' END
             WHERE conversation_id = '{group}'
            """);
        await cluster.RemovedAsync(alice, group, alice);
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData("owner", "admin", 204)]
    [InlineData("owner", "member", 204)]
    [InlineData("admin", "owner", 403)]
    [InlineData("admin", "admin", 403)]
    [InlineData("admin", "member", 204)]
    [InlineData("member", "owner", 403)]
    [InlineData("member", "admin", 403)]
    [InlineData("member", "member", 403)]
    public async Task BR006_who_may_remove_whom(string actorRole, string targetRole, int status)
    {
        var (owner, actor, target) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(owner, actor, target);
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversation_members
               SET role = CASE user_id WHEN '{actor.Id}' THEN '{actorRole}' WHEN '{target.Id}' THEN '{targetRole}'
                                       ELSE '{(actorRole == "owner" || targetRole == "owner" ? "member" : "owner")}' END
             WHERE conversation_id = '{group}'
            """);

        using var response = await cluster.RemoveAsync(actor, group, target.Id);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(status == 204 ? 2 : 1, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task People_without_access_get_404_and_repeating_a_removal_changes_nothing()
    {
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await cluster.RemovedAsync(alice, group, bob);

        using var byOutsider = await cluster.RemoveAsync(outsider, group, alice.Id);
        using var outsiderLeaves = await cluster.RemoveAsync(outsider, group, outsider.Id);
        using var byFormer = await cluster.RemoveAsync(bob, group, alice.Id);
        using var ofOutsider = await cluster.RemoveAsync(alice, group, outsider.Id);
        using var ofNoGroup = await cluster.RemoveAsync(alice, Cluster.NewId(), alice.Id);
        using var byNobody = await cluster.RemoveAsync(null, group, alice.Id);
        foreach (var response in new[] { byOutsider, outsiderLeaves, byFormer, ofOutsider, ofNoGroup })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, byNobody.StatusCode);
        await cluster.RemovedAsync(alice, group, bob);
        await cluster.RemovedAsync(bob, group, bob);
        Assert.Equal(2, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task FR095_a_removal_is_in_the_audit_log_and_leaving_is_not_and_both_write_their_event()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);

        await cluster.RemovedAsync(alice, group, bob);
        await cluster.RemovedAsync(carol, group, carol);

        Assert.Equal(
            $"conversation.member.removed user {alice.Id} user {bob.Id} {group} true",
            await cluster.QueryAsync<string>($"""
                SELECT string_agg(concat_ws(' ', action, actor_type, actor_id, target_type, target_id,
                                            metadata ->> 'conversation_id', (ip IS NOT NULL)::text), ';')
                  FROM platform.audit_logs WHERE target_id IN ('{bob.Id}', '{carol.Id}')
                """));
        foreach (var (person, by, reason, seq) in new[] { (bob, (Guid?)alice.Id, "removed", 2), (carol, null, "left", 3) })
        {
            var payload = JsonDocument.Parse((await cluster.QueryAsync<string>($"""
                SELECT payload::text FROM platform.outbox_events
                 WHERE aggregate_id = '{group}' AND type = '{MemberRemovedV1.EventType}' AND payload ->> 'user_id' = '{person.Id}'
                """))!).RootElement;
            Contract.Current.CheckRequest("MemberRemovedV1", payload);
            Assert.Equal(by, payload.GetProperty("removed_by").Deserialize<Guid?>());
            Assert.Equal(reason, payload.GetProperty("reason").GetString());
            Assert.Equal(seq, payload.GetProperty("seq").GetInt64());
            Assert.Equal(seq, payload.GetProperty("membership_version").GetInt64());
        }
    }
}
