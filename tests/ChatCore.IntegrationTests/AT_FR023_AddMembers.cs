using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.Results;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-023, BR-005, BR-006, BR-008: adding people to a group (flow F18).</summary>
public sealed class AT_FR023_AddMembers(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_owner_adds_somebody_they_see_the_group_from_that_moment_on_and_everyone_sees_the_system_message()
    {
        var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await cluster.SentAsync(alice, group, "before");

        await cluster.AddedAsync(alice, group, carol, dave);
        await cluster.SentAsync(alice, group, "after");

        Assert.Equal([1, 2, 3, 4], await cluster.ReadableSeqsAsync(bob, group));
        foreach (var added in new[] { carol, dave })
        {
            var history = await cluster.HistoryAsync(added, group);
            Assert.Equal([3, 4], history.Select(message => message.GetProperty("seq").GetInt64()));
            Assert.Equal("system.member_added", history[0].GetProperty("type").GetString());
            Assert.Equal(alice.Id, history[0].GetProperty("sender_id").GetGuid());
            var block = history[0].GetProperty("content")[0];
            Assert.Equal("member_added", block.GetProperty("event").GetString());
            Assert.Equal(alice.Id, block.GetProperty("actor_id").GetGuid());
            Assert.Equal([carol.Id, dave.Id], Groups.Ids(block.GetProperty("target_ids")));
            Assert.Equal("2 people were added to the group", history[0].GetProperty("fallback").GetString());

            var item = await cluster.InboxItemAsync(added, group);
            Assert.Equal("member", item.GetProperty("me").GetProperty("role").GetString());
            Assert.Equal(2, item.GetProperty("me").GetProperty("unread_count").GetInt64());
            Assert.Equal(4, item.GetProperty("member_count").GetInt32());
            Assert.Equal(2, item.GetProperty("head").GetProperty("membership_version").GetInt64());
        }

        await cluster.AssertConsistentAsync(group);
    }

    [Theory]
    [InlineData("after_seq=0")]
    [InlineData("before_seq=3")]
    [InlineData("around_seq=1")]
    public async Task BR008_no_query_returns_a_message_from_before_the_person_was_added(string query)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);
        await cluster.SentAsync(alice, group, "secret");
        await cluster.AddedAsync(alice, group, bob);

        using var response = await cluster.GetAsync(bob, $"/v1/conversations/{group}/messages?{query}");

        var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.DoesNotContain(page.GetProperty("items").EnumerateArray(), item => item.GetProperty("seq").GetInt64() < 3);
        Assert.False(page.GetProperty("has_more_before").GetBoolean());
    }

    [Fact]
    public async Task Added_person_gets_membership_changed_with_what_a_sync_would_return()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob);
        await using var ofAlice = await RealtimeClient.ConnectAsync(cluster.Gateway2, alice);

        await cluster.AddedAsync(alice, group, carol);

        // In any order: the protocol promises none (realtime-protocol §7).
        var (messages, change) = await ofCarol.ReceiveAsync(2, 2, "added");
        var changed = change!.Value;
        Assert.Equal(group, changed.GetProperty("conversation_id").GetGuid());
        var reloaded = await cluster.InboxItemAsync(carol, group);
        Assert.True(JsonElement.DeepEquals(reloaded, changed.GetProperty("conversation")), changed.GetRawText());
        Assert.True(JsonElement.DeepEquals(
            Assert.Single(await cluster.HistoryAsync(carol, group)), Assert.Single(messages)));

        // Also the device that added carol: the answer to its request does not contain the message.
        foreach (var socket in new[] { ofBob, ofAlice })
        {
            var message = Assert.Single((await socket.ReceiveAsync(2, 2)).Messages);
            Assert.Equal("system.member_added", message.GetProperty("type").GetString());
            Assert.Empty(await socket.DrainAsync());
        }
    }

    [Fact]
    public async Task BR006_owner_and_admin_may_add_and_everyone_else_gets_no_more_than_they_know()
    {
        var (alice, admin, member, former, outsider) =
            (User.Create(), User.Create(), User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, admin, member, former);
        await cluster.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET role = 'admin' WHERE conversation_id = '{group}' AND user_id = '{admin.Id}'");
        await cluster.RemovedAsync(alice, group, former);
        var before = await cluster.LastSeqAsync(group);

        using var byMember = await cluster.AddAsync(member, group, [Cluster.NewId()]);
        using var byFormer = await cluster.AddAsync(former, group, [former.Id]);
        using var byOutsider = await cluster.AddAsync(outsider, group, [outsider.Id]);
        using var toNothing = await cluster.AddAsync(alice, Cluster.NewId(), [outsider.Id]);
        using var byNobody = await cluster.AddAsync(null, group, [outsider.Id]);

        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Equal("group.role_required", await byMember.CodeAsync());
        Assert.Equal(HttpStatusCode.NotFound, byFormer.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byOutsider.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, toNothing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, byNobody.StatusCode);
        Assert.Equal(before, await cluster.LastSeqAsync(group));
        await cluster.AddedAsync(admin, group, outsider);
    }

    [Fact]
    public async Task Current_members_are_rejected_by_name_and_change_nothing()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        using var mixed = await cluster.AddAsync(alice, group, [bob.Id, carol.Id, alice.Id]);
        using var nobody = await cluster.AddAsync(alice, group, [bob.Id]);

        var result = await FLOW_F02_SendAcrossGateways.ReadAsync(mixed);
        Assert.Equal([carol.Id], Groups.Ids(result.GetProperty("added")));
        Assert.Equal(
            [(bob.Id, "already_member"), (alice.Id, "already_member")],
            result.GetProperty("rejected").EnumerateArray().Select(person =>
                (person.GetProperty("user_id").GetGuid(), person.GetProperty("reason").GetString()!)));
        Assert.Equal(HttpStatusCode.OK, nobody.StatusCode);
        Assert.Empty(Groups.Ids((await FLOW_F02_SendAcrossGateways.ReadAsync(nobody)).GetProperty("added")));
        Assert.Equal(2, await cluster.LastSeqAsync(group)); // Only the one that added carol.
        Assert.Equal("A person was added to the group", (await cluster.HistoryAsync(carol, group))[0].GetProperty("fallback").GetString());
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task People_who_are_not_active_cannot_be_added_and_the_others_are()
    {
        var (alice, member, bob) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, member);
        var hidden = new List<Guid> { Cluster.NewId() };
        foreach (var status in new[] { "unverified", "locked", "pending_deletion", "deleted" })
        {
            var person = User.Create();
            await cluster.SetStatusAsync(person, status);
            hidden.Add(person.Id);
        }

        await cluster.SetStatusAsync(member, "locked");

        using var mixed = await cluster.AddAsync(alice, group, [hidden[0], member.Id, bob.Id, .. hidden[1..]]);
        using var nobody = await cluster.AddAsync(alice, group, [hidden[1]]);

        Assert.Equal(HttpStatusCode.OK, mixed.StatusCode);
        var result = await FLOW_F02_SendAcrossGateways.ReadAsync(mixed);
        Assert.Equal([bob.Id], Groups.Ids(result.GetProperty("added")));
        Assert.Equal(
            [(hidden[0], "cannot_add"), (member.Id, "already_member"), .. hidden[1..].Select(id => (id, "cannot_add"))],
            result.GetProperty("rejected").EnumerateArray().Select(person =>
                (person.GetProperty("user_id").GetGuid(), person.GetProperty("reason").GetString()!)));
        Assert.Equal(HttpStatusCode.OK, nobody.StatusCode);
        Assert.Empty(Groups.Ids((await FLOW_F02_SendAcrossGateways.ReadAsync(nobody)).GetProperty("added")));
        Assert.Equal(2, await cluster.LastSeqAsync(group)); // One message, about bob only.
        Assert.Equal("A person was added to the group", (await cluster.HistoryAsync(bob, group))[0].GetProperty("fallback").GetString());
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Conversation_is_not_locked_while_Identity_is_asked()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);
        var asked = 0;
        await using var api = cluster.Start("api", services => services.AddSingleton<IUserDirectory>(
            new SlowDirectory(cluster.Api.Services.GetRequiredService<IUserDirectory>(), async () =>
            {
                asked++;
                // Needs the same lock; would not end if the addition held it.
                await cluster.SentAsync(alice, group, "meanwhile");
            })));

        using var response = await cluster.AddAsync(alice, group, [bob.Id], api: api);

        Assert.Equal([bob.Id], Groups.Ids((await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("added")));
        Assert.Equal(1, asked);
        Assert.Equal([3], await cluster.ReadableSeqsAsync(bob, group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task BR005_a_group_never_has_more_than_500_members_and_then_nobody_is_added()
    {
        var alice = User.Create();
        var others = Enumerable.Range(0, 497).Select(_ => User.Create()).ToArray();
        var group = await cluster.CreateGroupAsync(alice, others);
        Guid[] three = [User.Create().Id, User.Create().Id, User.Create().Id];

        using var tooMany = await cluster.AddAsync(alice, group, three);
        // Somebody who is a member already takes no new place.
        using var fits = await cluster.AddAsync(alice, group, [three[0], three[1], others[0].Id]);
        using var full = await cluster.AddAsync(alice, group, [three[2]]);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal("group.too_many_members", await tooMany.CodeAsync());
        Assert.Equal(HttpStatusCode.OK, fits.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, full.StatusCode);
        Assert.Equal(2, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
    }

    [Fact]
    public async Task Hundred_people_fit_into_one_request_and_one_message()
    {
        var alice = User.Create();
        var people = Enumerable.Range(0, 100).Select(_ => User.Create()).ToArray();
        var group = await cluster.CreateGroupAsync(alice);

        await cluster.AddedAsync(alice, group, people);
        using var tooMany = await cluster.AddAsync(alice, group, [.. Enumerable.Range(0, 101).Select(_ => Cluster.NewId())]);

        Assert.Equal(2, await cluster.LastSeqAsync(group));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }

    [Fact]
    public async Task INV15_nobody_is_added_to_a_direct_conversation()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var direct = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await cluster.ExecuteAsync(
            $"UPDATE messaging.conversations SET kind = 'direct', direct_key = '{direct}' WHERE id = '{direct}'");

        using var add = await cluster.AddAsync(alice, direct, [Cluster.NewId()]);
        using var leave = await cluster.RemoveAsync(alice, direct, alice.Id);
        using var remove = await cluster.RemoveAsync(alice, direct, bob.Id);

        foreach (var response in new[] { add, leave, remove })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("conversation.not_a_group", await response.CodeAsync());
        }

        Assert.Equal(2, await cluster.CountAsync(
            $"messaging.conversation_members WHERE conversation_id = '{direct}' AND left_at_seq IS NULL"));
    }

    [Theory]
    [InlineData("{}", "required")]
    [InlineData("""{"user_ids": []}""", "required")]
    [InlineData(
        """{"user_ids": ["0193b0d1-1111-7aaa-8bbb-ccccdddd0001", "0193b0d1-1111-7aaa-8bbb-ccccdddd0001"]}""", "duplicate")]
    [InlineData("""{"user_ids": ["bob"]}""", null)]
    public async Task Invalid_list_is_refused(string body, string? code)
    {
        var alice = User.Create();
        var group = await cluster.CreateGroupAsync(alice);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/conversations/{group}/members");
        request.Headers.Authorization = new("Bearer", alice.Token);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (code is not null)
        {
            var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
            Assert.Equal(("/user_ids", code), (error.GetProperty("pointer").GetString(), error.GetProperty("code").GetString()));
        }
    }

    [Fact]
    public async Task Repeated_request_gets_the_first_answer_even_after_the_person_has_left_again()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);
        var key = Cluster.NewId().ToString();
        using var first = await cluster.AddAsync(alice, group, [bob.Id], key);
        await cluster.RemovedAsync(bob, group, bob);

        using var second = await cluster.AddAsync(alice, group, [bob.Id], key);
        using var other = await cluster.AddAsync(alice, group, [Cluster.NewId()], key);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(
            (await FLOW_F02_SendAcrossGateways.ReadAsync(first)).GetRawText(),
            (await FLOW_F02_SendAcrossGateways.ReadAsync(second)).GetRawText());
        Assert.Equal("idempotency_key_reused", await other.CodeAsync());
        Assert.Equal(3, await cluster.LastSeqAsync(group)); // Bob stays outside.
    }

    [Fact]
    public async Task INV22_members_message_events_and_key_are_stored_together_or_not_at_all()
    {
        await using var api = cluster.Start("api", services => services.AddSingleton<IOutboxWriter>(new BrokenOutbox()));
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        var key = Cluster.NewId().ToString();
        // The contract does not promise a 500, so the usual client would complain.
        using var client = new HttpClient { BaseAddress = api.Client.BaseAddress };

        using var add = await cluster.CallAsync(
            HttpMethod.Post, $"/v1/conversations/{group}/members", alice, new { user_ids = new[] { carol.Id } }, key, client: client);
        using var remove = await cluster.CallAsync(
            HttpMethod.Delete, $"/v1/conversations/{group}/members/{bob.Id}", alice, client: client);

        Assert.Equal(HttpStatusCode.InternalServerError, add.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, remove.StatusCode);
        Assert.Equal(1, await cluster.LastSeqAsync(group));
        await cluster.AssertConsistentAsync(group);
        using var again = await cluster.AddAsync(alice, group, [carol.Id], key);
        Assert.Equal([carol.Id], Groups.Ids((await FLOW_F02_SendAcrossGateways.ReadAsync(again)).GetProperty("added")));
    }

    [Fact]
    public async Task Writes_the_events_of_the_catalogue()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);

        await cluster.AddedAsync(alice, group, bob);

        var added = await EventAsync(group, MemberAddedV1.EventType, 2);
        Contract.Current.CheckRequest("MemberAddedV1", added);
        Assert.Equal([bob.Id], Groups.Ids(added.GetProperty("user_ids")));
        Assert.Equal(alice.Id, added.GetProperty("added_by").GetGuid());
        Assert.Equal(2, added.GetProperty("membership_version").GetInt64());
        var message = await EventAsync(group, MessageCreatedV1.EventType, 2);
        Contract.Current.CheckRequest("MessageCreatedV1", message);
        Assert.Equal("system.member_added", message.GetProperty("type").GetString());
        Assert.Equal(2, message.GetProperty("membership_version").GetInt64());
    }

    [Fact]
    public async Task Hook_can_refuse_the_change_and_nobody_can_send_the_system_types()
    {
        await using var api = cluster.Start(
            "api", services => services.AddSingleton<IBeforePersistHook>(new RefusingHook()));
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        using var refused = await cluster.AddAsync(alice, group, [User.Create().Id], api: api);
        Assert.Equal("test.refused", await refused.CodeAsync());
        foreach (var type in new[] { "member_added", "member_removed", "member_left" })
        {
            using var forged = await cluster.SendBodyAsync(alice, group, new
            {
                client_msg_id = Cluster.NewId(),
                type = $"system.{type}",
                content = new[] { new { type = "system", @event = type, actor_id = bob.Id, target_ids = new[] { bob.Id } } },
            });
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        }

        Assert.Equal(1, await cluster.LastSeqAsync(group));
    }

    [Fact]
    public async Task BR025_changing_members_counts_like_sending()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:SendPerUser:Permits", "2"), ("RateLimits:SendPerUser:Seconds", "3600"));
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice);

        using var add = await cluster.AddAsync(alice, group, [bob.Id], api: api);
        using var remove = await cluster.RemoveAsync(alice, group, bob.Id, api);
        using var addAgain = await cluster.AddAsync(alice, group, [bob.Id], api: api);
        using var removeAgain = await cluster.RemoveAsync(alice, group, bob.Id, api);

        Assert.Equal(HttpStatusCode.OK, add.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, addAgain.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, removeAgain.StatusCode);
        Assert.NotNull(addAgain.Headers.RetryAfter);
    }

    [Fact]
    public async Task Given_the_flag_is_off_nobody_is_added_but_people_can_still_leave()
    {
        await using var api = cluster.Start("api", ("Features:conversations.add_members", "false"));
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);

        using var add = await cluster.AddAsync(alice, group, [Cluster.NewId()], api: api);
        using var leave = await cluster.RemoveAsync(bob, group, bob.Id, api);
        // What was done before is still reported as done.
        var (carol, key) = (User.Create().Id, Cluster.NewId().ToString());
        using var before = await cluster.AddAsync(alice, group, [carol], key);
        using var repeated = await cluster.AddAsync(alice, group, [carol], key, api);

        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, add.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);
    }

    private async Task<JsonElement> EventAsync(Guid group, string type, long seq) => JsonDocument.Parse(
        (await cluster.QueryAsync<string>($"""
            SELECT payload::text FROM platform.outbox_events
             WHERE aggregate_id = '{group}' AND type = '{type}' AND payload ->> 'seq' = '{seq}'
            """))!).RootElement;

    private sealed class SlowDirectory(IUserDirectory inner, Func<Task> meanwhile) : IUserDirectory
    {
        public async Task<IReadOnlyDictionary<Guid, DirectoryEntry>> FindAsync(
            Guid workspaceId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
        {
            await meanwhile().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            return await inner.FindAsync(workspaceId, userIds, cancellationToken);
        }
    }

    /// <summary>Fails at the last event, when everything else has been written.</summary>
    private sealed class BrokenOutbox : IOutboxWriter
    {
        public Task AddAsync(OutboxEvent outboxEvent, DbTransaction transaction, CancellationToken cancellationToken) =>
            outboxEvent.Data is MessageCreatedV1
                ? throw new InvalidOperationException("The test wants this to fail")
                : Task.CompletedTask;
    }

    private sealed class RefusingHook : IBeforePersistHook
    {
        public int Order => 500;

        public ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
            MessageDraft draft, SendContext context, CancellationToken cancellationToken) => ValueTask.FromResult(
                context.SenderKind == PrincipalKinds.System
                    ? new Failure(FailureKind.RuleViolation, "test.refused")
                    : (Result<MessageDraft>)draft);
    }
}
