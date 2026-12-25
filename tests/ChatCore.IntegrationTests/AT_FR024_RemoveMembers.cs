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
            var changed = (await socket.ReceiveAsync(2, 2, "removed")).Change!.Value;
            // Applying the event gives the same as reloading.
            var reloaded = await cluster.InboxItemAsync(bob, group);
            Assert.True(JsonElement.DeepEquals(reloaded, changed.GetProperty("conversation")), changed.GetRawText());
        }

        await cluster.SentAsync(alice, group, "secret");

        await ofCarol.ReceiveAsync(2, 3); // On the same gateway as bob, so his frames have been sent as well.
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
        await ofBob.ReceiveAsync(5, 6, "added", neverSeq: 4);
        await cluster.SentAsync(bob, group, "hello again");
        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task BR008_name_and_picture_stay_as_they_were_at_the_removal_and_there_is_no_member_count(
        bool leaves, bool hadPicture)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        Guid? picture = hadPicture ? Cluster.NewId() : null;
        await cluster.RenameAsync(group, "then", picture);
        var laterPicture = Cluster.NewId();
        // Nothing can change a group before STORY-0206. This does it before the removal is committed, so also before
        // anything is sent.
        await cluster.ExecuteAsync($"""
            CREATE FUNCTION messaging.rename_{group:N}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
              UPDATE messaging.conversations SET title = 'later', avatar_attachment_id = '{laterPicture}' WHERE id = '{group}';
              RETURN NULL;
            END $$;
            CREATE TRIGGER rename_{group:N} AFTER UPDATE OF left_at_seq ON messaging.conversation_members FOR EACH ROW
              WHEN (NEW.conversation_id = '{group}') EXECUTE FUNCTION messaging.rename_{group:N}()
            """);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        await cluster.RemovedAsync(leaves ? bob : alice, group, bob);

        var sent = (await ofBob.ReceiveAsync(2, 2, "removed")).Change!.Value.GetProperty("conversation");
        var read = await cluster.InboxItemAsync(bob, group);
        foreach (var conversation in new[] { sent, read })
        {
            Assert.Equal(("then", picture), Groups.NameAndPicture(conversation));
            Assert.False(conversation.TryGetProperty("member_count", out _));
        }

        var ofCarol = await cluster.InboxItemAsync(carol, group);
        Assert.Equal(("later", laterPicture), Groups.NameAndPicture(ofCarol));
        Assert.Equal(2, ofCarol.GetProperty("member_count").GetInt32());
    }

    [Fact]
    public async Task BR008_added_again_they_see_the_group_as_it_is_and_after_the_next_removal_as_it_was_then()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await cluster.RenameAsync(group, "first", Cluster.NewId());
        await cluster.RemovedAsync(alice, group, bob);
        await cluster.RenameAsync(group, "second", null);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        await cluster.AddedAsync(alice, group, bob);

        var sent = (await ofBob.ReceiveAsync(3, 3, "added")).Change!.Value.GetProperty("conversation");
        foreach (var conversation in new[] { sent, await cluster.InboxItemAsync(bob, group) })
        {
            Assert.Equal(("second", null), Groups.NameAndPicture(conversation));
            Assert.Equal(2, conversation.GetProperty("member_count").GetInt32());
        }

        await cluster.RenameAsync(group, "third", null);
        Assert.Equal(("third", null), Groups.NameAndPicture(await cluster.InboxItemAsync(bob, group)));
        await cluster.RemovedAsync(alice, group, bob);
        await cluster.RenameAsync(group, "fourth", Cluster.NewId());
        Assert.Equal(("third", null), Groups.NameAndPicture(await cluster.InboxItemAsync(bob, group)));
    }

    [Fact]
    public async Task BR008_removed_by_an_api_of_the_previous_release_they_still_see_a_name()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        var picture = Cluster.NewId();
        await cluster.RenameAsync(group, "then", picture);

        // The statement of that release, which does not know the new columns.
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversations
               SET last_seq = 2, membership_version = membership_version + 1, member_count = 1 WHERE id = '{group}';
            INSERT INTO messaging.messages (conversation_id, seq, id, workspace_id, sender_id, type, content, fallback)
            SELECT conversation_id, 2, gen_random_uuid(), workspace_id, sender_id, 'system.member_removed',
                   '[]', 'x' FROM messaging.messages WHERE conversation_id = '{group}';
            UPDATE messaging.conversation_members SET left_at_seq = 2, left_at = now()
             WHERE conversation_id = '{group}' AND user_id = '{bob.Id}'
            """);

        var item = await cluster.InboxItemAsync(bob, group);
        Assert.Equal(("then", picture), Groups.NameAndPicture(item));
        Assert.False(item.TryGetProperty("member_count", out _));
    }

    [Fact]
    public async Task BR008_nothing_a_former_member_can_get_changes_with_what_happens_in_the_group_afterwards()
    {
        var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
        // Bob has created the group, so the key of that request is his as well.
        var key = Cluster.NewId().ToString();
        var newGroup = new { title = "x", member_ids = new[] { alice.Id, carol.Id } };
        using var created = await cluster.CallAsync(HttpMethod.Post, "/v1/conversations/groups", bob, newGroup, key);
        var group = (await FLOW_F02_SendAcrossGateways.ReadAsync(created)).GetProperty("id").GetGuid();
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET role = CASE WHEN user_id = '{alice.Id}' THEN 'owner' ELSE 'admin' END
             WHERE conversation_id = '{group}'
            """);
        var clientMsgId = Cluster.NewId();
        using var own = await cluster.SendAsync(bob, group, "mine", clientMsgId);
        await cluster.RemovedAsync(alice, group, bob); // 3
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);
        var before = await EverythingAsync();

        await cluster.SentAsync(alice, group, "secret"); // 4
        await cluster.AddedAsync(alice, group, dave); // 5
        await cluster.RemovedAsync(alice, group, carol); // 6
        await cluster.RenameAsync(group, "later", Cluster.NewId());
        await cluster.ExecuteAsync($"UPDATE messaging.conversations SET last_mod_seq = 7 WHERE id = '{group}'");

        Assert.Equal(before, await EverythingAsync());
        await ofCarol.ReceiveAsync(4, 6, "removed"); // On the same gateway as bob.
        Assert.DoesNotContain(
            await ofBob.DrainAsync(),
            frame => frame.GetProperty("type").GetString() != "membership.changed"
                && frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64() > 3);

        async Task<string[]> EverythingAsync()
        {
            var answers = new List<string> { (await cluster.InboxItemAsync(bob, group)).GetRawText() };
            var messages = $"/v1/conversations/{group}/messages";
            foreach (var query in new[] { "after_seq=0", "after_seq=3", "before_seq=4", "before_seq=100", "around_seq=3", "around_seq=5" })
            {
                await AddAsync(await cluster.GetAsync(bob, $"{messages}?{query}"));
            }

            await AddAsync(await cluster.SendAsync(bob, group, "mine", clientMsgId));
            await AddAsync(await cluster.SendAsync(bob, group, "new"));
            await AddAsync(await cluster.AddAsync(bob, group, [dave.Id]));
            foreach (var person in new[] { alice, bob, carol, dave })
            {
                await AddAsync(await cluster.RemoveAsync(bob, group, person.Id));
            }

            await AddAsync(await cluster.CallAsync(HttpMethod.Post, "/v1/conversations/groups", bob, newGroup, key));
            return [.. answers];

            async Task AddAsync(HttpResponseMessage response)
            {
                using (response)
                {
                    var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                    answers.Add($"{(int)response.StatusCode} {(response.IsSuccessStatusCode ? body : "")}");
                }
            }
        }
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

        await cluster.RoleChangedAsync(alice, group, bob, "owner");
        await cluster.RemovedAsync(alice, group, alice);
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task BR007_an_owner_who_is_alone_leaves_and_nobody_has_access_to_the_group_any_more()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await cluster.RemovedAsync(alice, group, bob); // 2
        await using var ofAlice = await RealtimeClient.ConnectAsync(cluster.Gateway1, alice);
        await using var phoneOfAlice = await RealtimeClient.ConnectAsync(cluster.Gateway2, alice.OnAnotherDevice());

        await cluster.RemovedAsync(alice, group, alice); // 3

        Assert.Equal("archived 0 3 3 system.member_left", await cluster.QueryAsync<string>($"""
            SELECT concat_ws(' ', c.status, c.member_count, c.last_seq, m.left_at_seq, l.type)
              FROM messaging.conversations c
              JOIN messaging.conversation_members m ON m.conversation_id = c.id AND m.user_id = '{alice.Id}'
              JOIN messaging.messages l ON l.conversation_id = c.id AND l.seq = c.last_seq
             WHERE c.id = '{group}'
            """));
        await cluster.AssertConsistentAsync(group);
        // Every device learns that the conversation is gone, as a reload shows it: it is not in the list any more.
        foreach (var socket in new[] { ofAlice, phoneOfAlice })
        {
            var changed = (await socket.ReceiveAsync(3, 3, "removed")).Change!.Value;
            Assert.Equal(group, changed.GetProperty("conversation_id").GetGuid());
            Assert.False(changed.TryGetProperty("conversation", out _));
        }

        foreach (var person in new[] { alice, bob })
        {
            foreach (var filter in new[] { "main", "archived", "requests" })
            {
                using var inbox = await cluster.GetAsync(person, $"/v1/sync/inbox?filter={filter}");
                Assert.Empty((await FLOW_F02_SendAcrossGateways.ReadAsync(inbox)).GetProperty("items").EnumerateArray());
            }

            using var history = await cluster.GetAsync(person, $"/v1/conversations/{group}/messages?after_seq=0");
            using var members = await cluster.GetAsync(person, $"/v1/conversations/{group}/members");
            using var send = await cluster.SendAsync(person, group, "x");
            using var add = await cluster.AddAsync(person, group, [person.Id]);
            using var change = await cluster.ChangeRoleAsync(person, group, person.Id, "owner");
            using var leave = await cluster.RemoveAsync(person, group, person.Id);
            foreach (var response in new[] { history, members, send, add, change, leave })
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }

        Assert.Equal(3, await cluster.LastSeqAsync(group));
        var payload = JsonDocument.Parse((await cluster.QueryAsync<string>($"""
            SELECT payload::text FROM platform.outbox_events
             WHERE aggregate_id = '{group}' AND type = '{ConversationUpdatedV1.EventType}'
            """))!).RootElement;
        Contract.Current.CheckRequest("ConversationUpdatedV1", payload);
        Assert.Equal(["status"], payload.GetProperty("changed").EnumerateArray().Select(part => part.GetString()));
        Assert.Equal(3, payload.GetProperty("seq").GetInt64());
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
