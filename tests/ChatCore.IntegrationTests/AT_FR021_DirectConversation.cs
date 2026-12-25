using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.RateLimiting;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-021, BR-004, INV-14, INV-15: opening a 1-1 conversation (flow F18).</summary>
public sealed class AT_FR021_DirectConversation(Cluster cluster) : IClassFixture<Cluster>
{
    private const string Route = "/v1/conversations/direct";
    private const int Rounds = 20;

    [Fact]
    public async Task Given_no_conversation_it_is_created_and_both_can_use_it()
    {
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());

        var created = await OpenedAsync(alice, bob, HttpStatusCode.Created);

        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("direct", created.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("title").ValueKind);
        Assert.Equal(2, created.GetProperty("member_count").GetInt32());
        Assert.Equal(0, created.GetProperty("head").GetProperty("last_seq").GetInt64());
        Assert.Equal("member", created.GetProperty("me").GetProperty("role").GetString());
        AssertPerson(bob, created.GetProperty("peer"));
        AssertPerson(alice, (await cluster.InboxItemAsync(bob, id)).GetProperty("peer"));
        // The answer is what a sync returns, so a client may store it as it is.
        Assert.True(JsonElement.DeepEquals(created, await cluster.InboxItemAsync(alice, id)), created.GetRawText());

        await cluster.SentAsync(alice, id, "Chào Bình");
        await cluster.SentAsync(bob, id, "Chào An");
        Assert.Equal([1, 2], await cluster.ReadableSeqsAsync(alice, id));
        Assert.Equal([1, 2], await cluster.ReadableSeqsAsync(bob, id));
        using var history = await cluster.GetAsync(outsider, $"/v1/conversations/{id}/messages?after_seq=0");
        using var send = await cluster.SendAsync(outsider, id, "x");
        using var add = await cluster.AddAsync(alice, id, [outsider.Id]);
        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal("conversation.not_a_group", await add.CodeAsync()); // INV-15
        Assert.Equal(2, await cluster.CountAsync(
            $"platform.outbox_events WHERE aggregate_id = '{id}' AND payload ->> 'conversation_kind' = 'direct'"));
    }

    [Fact]
    public async Task Given_one_exists_the_same_one_opens_for_both_with_its_messages()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var id = (await OpenedAsync(alice, bob, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await cluster.SentAsync(alice, id, "x");

        foreach (var (me, peer) in new[] { (alice, bob), (bob, alice) })
        {
            var opened = await OpenedAsync(me, peer, HttpStatusCode.OK);

            Assert.Equal(id, opened.GetProperty("id").GetGuid());
            AssertPerson(peer, opened.GetProperty("peer"));
            Assert.True(JsonElement.DeepEquals(opened, await cluster.InboxItemAsync(me, id)), opened.GetRawText());
        }

        await AssertStoredOnceAsync(alice, bob);
    }

    [Fact]
    public async Task INV14_both_people_opening_at_the_same_time_get_one_conversation()
    {
        await using var api = cluster.Start("api", cluster.ConnectionStringWithPool(40));
        for (var round = 0; round < Rounds; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());

            var answers = await Task.WhenAll(OpenAsync(alice, bob, api), OpenAsync(bob, alice, cluster.Api));

            await AssertOneCreatedAsync(answers);
            await AssertStoredOnceAsync(alice, bob);
        }
    }

    [Fact]
    public async Task INV14_one_person_opening_several_times_at_once_gets_one_conversation()
    {
        await using var api = cluster.Start("api", cluster.ConnectionStringWithPool(40));
        for (var round = 0; round < Rounds; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());

            var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => OpenAsync(alice, bob, api)));

            await AssertOneCreatedAsync(answers);
            await AssertStoredOnceAsync(alice, bob);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task INV14_a_request_waits_for_another_one_that_is_storing_the_same_pair(bool isCommitted)
    {
        var (alice, bob) = (User.Create(), User.Create());
        await cluster.StorePeopleAsync();
        await using var other = await HeldConversation.LockAsync(cluster, Guid.Empty);
        var id = Cluster.NewId();
        await other.ExecuteAsync($"""
            INSERT INTO messaging.conversations (id, workspace_id, kind, direct_key, created_by, membership_version, member_count)
            VALUES ('{id}', '{Cluster.WorkspaceId}', 'direct', '{Key(alice, bob)}', '{bob.Id}', 1, 2);
            INSERT INTO messaging.conversation_members (conversation_id, user_id, workspace_id, joined_at_seq)
            VALUES ('{id}', '{alice.Id}', '{Cluster.WorkspaceId}', 0), ('{id}', '{bob.Id}', '{Cluster.WorkspaceId}', 0)
            """);
        var opening = OpenAsync(alice, bob);
        await other.WaitForWaitingAsync();

        await other.ExecuteAsync(isCommitted ? "COMMIT" : "ROLLBACK");

        using var response = await opening;
        Assert.Equal(isCommitted ? HttpStatusCode.OK : HttpStatusCode.Created, response.StatusCode);
        var opened = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(isCommitted, opened.GetProperty("id").GetGuid() == id);
        AssertPerson(bob, opened.GetProperty("peer"));
    }

    [Fact]
    public async Task Opening_while_the_other_account_is_being_suspended_creates_everything_or_nothing()
    {
        await using var api = cluster.Start("api", cluster.ConnectionStringWithPool(40));
        for (var round = 0; round < Rounds; round++)
        {
            var bob = User.Create();
            var people = Enumerable.Range(0, 8).Select(_ => User.Create()).ToArray();
            await cluster.StorePeopleAsync();

            var openings = people.Select(person => OpenAsync(person, bob, api)).ToArray();
            await cluster.SetStatusAsync(bob, "locked");
            var answers = await Task.WhenAll(openings);

            foreach (var (person, answer) in people.Zip(answers))
            {
                using (answer)
                {
                    Assert.True(answer.StatusCode is HttpStatusCode.Created or HttpStatusCode.NotFound, $"{answer.StatusCode}");
                    if (answer.StatusCode == HttpStatusCode.Created)
                    {
                        await AssertStoredOnceAsync(person, bob);
                    }
                    else
                    {
                        Assert.Equal(0, await cluster.CountAsync($"messaging.conversations WHERE created_by = '{person.Id}'"));
                    }
                }
            }

            using var afterwards = await OpenAsync(User.Create(), bob, api);
            Assert.Equal(HttpStatusCode.NotFound, afterwards.StatusCode);
        }
    }

    [Fact]
    public async Task A_suspension_counts_from_its_commit_and_nobody_waits_for_it()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await cluster.StorePeopleAsync();
        await using var administrator = await HeldConversation.LockAsync(cluster, Guid.Empty);
        await administrator.ExecuteAsync($"UPDATE identity.users SET status = 'locked' WHERE id = '{bob.Id}'");

        var before = await OpenedAsync(alice, bob, HttpStatusCode.Created); // Would not end if it waited.
        await administrator.ReleaseAsync();
        using var after = await OpenAsync(carol, bob);
        var again = await OpenedAsync(alice, bob, HttpStatusCode.OK);

        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
        Assert.True(JsonElement.DeepEquals(before, again)); // Also the peer: a suspension is not shown.
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("unverified")]
    [InlineData("locked")]
    [InlineData("pending_deletion")]
    [InlineData("deleted")]
    [InlineData("another workspace")]
    public async Task Nobody_opens_a_conversation_with_somebody_who_is_not_active(string state)
    {
        var (alice, bob) = (User.Create(), User.Create());
        if (state == "unknown")
        {
            bob = new User(Cluster.NewId(), Cluster.NewId());
        }
        else if (state == "another workspace")
        {
            await cluster.StorePeopleAsync();
            await cluster.MoveToAnotherWorkspaceAsync(bob);
        }
        else
        {
            await cluster.SetStatusAsync(bob, state);
        }

        using var response = await OpenAsync(alice, bob);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal("not_found", problem.GetProperty("code").GetString());
        Assert.False(problem.TryGetProperty("detail", out _)); // Nothing about the reason.
        Assert.Equal(0, await cluster.CountAsync($"messaging.conversations WHERE created_by = '{alice.Id}'"));
    }

    [Theory]
    [InlineData("active", false)]
    [InlineData("locked", false)]
    [InlineData("pending_deletion", false)]
    [InlineData("deleted", true)]
    [InlineData(null, true)] // The row is gone.
    public async Task Peer_shows_a_deletion_but_no_other_state(string? status, bool isDeleted)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var id = (await OpenedAsync(alice, bob, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        if (status is null)
        {
            await cluster.ExecuteAsync($"DELETE FROM identity.users WHERE id = '{bob.Id}'");
        }
        else
        {
            await cluster.SetStatusAsync(bob, status);
        }

        var peer = (await cluster.InboxItemAsync(alice, id)).GetProperty("peer");
        var opened = (await OpenedAsync(alice, bob, HttpStatusCode.OK)).GetProperty("peer");

        Assert.True(JsonElement.DeepEquals(peer, opened));
        if (!isDeleted)
        {
            AssertPerson(bob, peer);
            return;
        }

        // The row still had the name and the username.
        Assert.Equal(bob.Id, peer.GetProperty("id").GetGuid());
        Assert.Equal("Deleted user", peer.GetProperty("display_name").GetString());
        Assert.Equal(JsonValueKind.Null, peer.GetProperty("username").ValueKind);
        Assert.Equal(JsonValueKind.Null, peer.GetProperty("avatar_attachment_id").ValueKind);
        Assert.True(peer.GetProperty("deleted").GetBoolean());
    }

    [Fact]
    public async Task FM08_a_page_with_many_people_takes_one_query_in_each_module()
    {
        var alice = User.Create();
        var people = Enumerable.Range(0, 25).Select(_ => User.Create()).ToArray();
        foreach (var person in people)
        {
            await OpenedAsync(alice, person, HttpStatusCode.Created);
        }

        await cluster.CreateGroupAsync(alice, people[0]);
        var traceId = ActivityTraceId.CreateRandom().ToHexString();
        var statements = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.TraceId.ToHexString() == traceId)
                {
                    statements.Enqueue(string.Join(' ', activity.TagObjects.Select(tag => $"{tag.Value}")));
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/sync/inbox");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", alice.Token);
        request.Headers.Add("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");

        using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        var items = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(26, items.Length);
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("peer").ValueKind); // The group.
        Assert.Equal(
            people.Reverse().Select(person => person.Id),
            items[1..].Select(item => item.GetProperty("peer").GetProperty("id").GetGuid()));
        Assert.Single(statements, text => text.Contains("messaging.", StringComparison.Ordinal));
        Assert.Single(statements, text => text.Contains("identity.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BR004_nobody_opens_a_conversation_with_themselves()
    {
        var alice = User.Create();

        using var response = await OpenAsync(alice, alice);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("conversation.with_yourself", await response.CodeAsync());
        Assert.Equal(0, await cluster.CountAsync($"messaging.conversation_members WHERE user_id = '{alice.Id}'"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"user_id": null}""")]
    [InlineData("""{"user_id": "bob"}""")]
    [InlineData("""{"user_id": ["0193b0d1-1111-7aaa-8bbb-ccccdddd0001"]}""")]
    [InlineData("[]")]
    public async Task Invalid_body_is_a_bad_request(string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", User.Create().Token);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_sign_in_nothing_is_opened()
    {
        using var response = await OpenAsync(null, User.Create());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task BR025_only_new_conversations_count_towards_the_limit()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:CreateDirectPerUser:Permits", "2"), ("RateLimits:CreateDirectPerUser:Seconds", "3600"));
        var (alice, bob, carol, dave, locked) =
            (User.Create(), User.Create(), User.Create(), User.Create(), User.Create());
        await cluster.SetStatusAsync(locked, "locked");
        for (var attempt = 0; attempt < 4; attempt++)
        {
            using var refused = await OpenAsync(alice, locked, api);
            using var opened = await OpenAsync(alice, bob, api);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            Assert.Equal(attempt == 0 ? HttpStatusCode.Created : HttpStatusCode.OK, opened.StatusCode);
        }

        using var second = await OpenAsync(alice, carol, api);
        using var rejected = await OpenAsync(alice, dave, api);
        using var existing = await OpenAsync(alice, bob, api);
        using var byOther = await OpenAsync(dave, alice, api);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        Assert.Equal(HttpStatusCode.Created, byOther.StatusCode);
    }

    [Fact]
    public async Task BR025_a_request_that_was_not_the_first_gives_its_permit_back()
    {
        await using var api = cluster.Start(
            "api",
            ("RateLimits:CreateDirectPerUser:Permits", "2"),
            ("RateLimits:CreateDirectPerUser:Seconds", "3600"));
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await cluster.StorePeopleAsync();
        await using var other = await HeldConversation.LockAsync(cluster, Guid.Empty);
        await other.ExecuteAsync($"""
            INSERT INTO messaging.conversations (id, workspace_id, kind, direct_key, created_by, membership_version, member_count)
            VALUES ('{Cluster.NewId()}', '{Cluster.WorkspaceId}', 'direct', '{Key(alice, bob)}', '{bob.Id}', 1, 2);
            INSERT INTO messaging.conversation_members (conversation_id, user_id, workspace_id, joined_at_seq)
            SELECT id, person, workspace_id, 0 FROM messaging.conversations, unnest(ARRAY['{alice.Id}', '{bob.Id}']::uuid[]) AS person
             WHERE direct_key = '{Key(alice, bob)}'
            """);
        var opening = OpenAsync(alice, bob, api);
        await other.WaitForWaitingAsync();
        await other.ReleaseAsync();
        using var found = await opening;

        using var first = await OpenAsync(alice, carol, api);
        using var second = await OpenAsync(alice, User.Create(), api);

        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
    }

    [Fact]
    public async Task BR025_a_request_without_a_permit_opens_what_its_twin_has_created_with_the_last_one()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var id = Guid.Empty;
        await using var api = cluster.Start("api", services => services.AddSingleton<IRateLimiter>(
            new RefusingLimiter(async () =>
                id = (await OpenedAsync(alice, bob, HttpStatusCode.Created)).GetProperty("id").GetGuid())));

        using var response = await OpenAsync(alice, bob, api);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task SEC003_nobody_can_test_without_a_limit_which_accounts_are_active()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:CheckPeoplePerUser:Permits", "4"), ("RateLimits:CheckPeoplePerUser:Seconds", "3600"));
        var (alice, bob, locked) = (User.Create(), User.Create(), User.Create());
        await OpenedAsync(alice, bob, HttpStatusCode.Created);
        await cluster.SetStatusAsync(locked, "locked");
        var group = new { title = "x", member_ids = new[] { locked.Id } };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var direct = await OpenAsync(alice, locked, api);
            using var asGroup = await cluster.CallAsync(HttpMethod.Post, "/v1/conversations/groups", alice, group, api: api);
            Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, asGroup.StatusCode);
        }

        using var directAgain = await OpenAsync(alice, locked, api);
        using var groupAgain = await cluster.CallAsync(HttpMethod.Post, "/v1/conversations/groups", alice, group, api: api);
        using var existing = await OpenAsync(alice, bob, api);

        Assert.Equal(HttpStatusCode.TooManyRequests, directAgain.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, groupAgain.StatusCode);
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
    }

    [Fact]
    public async Task FM08_the_members_of_a_group_are_not_read_for_the_list()
    {
        var alice = User.Create();
        await cluster.CreateConversationAsync([alice.Id, .. Enumerable.Range(0, 400).Select(_ => Cluster.NewId())]);
        const string RowsRead = """
            SELECT (SELECT sum(idx_tup_read) FROM pg_stat_user_indexes WHERE relname = 'conversation_members')::bigint
                 + (SELECT seq_tup_read FROM pg_stat_user_tables WHERE relname = 'conversation_members')
            """;
        // PostgreSQL adds the numbers of a connection when it ends, so this host has connections of its own.
        var before = await cluster.QueryAsync<long>(RowsRead);
        await using (var api = cluster.Start("api"))
        {
            using var response = await cluster.GetAsync(alice, "/v1/sync/inbox", api);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var read = 0L;
        for (var attempt = 0; read == 0 && attempt < 500; attempt++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            read = await cluster.QueryAsync<long>(RowsRead) - before;
        }

        Assert.InRange(read, 1, 100);
    }

    [Fact]
    public async Task Given_the_flag_is_off_nothing_new_is_created_but_what_exists_still_opens()
    {
        await using var api = cluster.Start("api", ("Features:conversations.create_direct", "false"));
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        await OpenedAsync(alice, bob, HttpStatusCode.Created);

        using var existing = await OpenAsync(alice, bob, api);
        using var another = await OpenAsync(alice, carol, api);

        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, another.StatusCode);
    }

    [Fact]
    public async Task Conversation_members_and_event_are_stored_together_or_not_at_all()
    {
        await using var api = cluster.Start("api", services => services.AddSingleton<IOutboxWriter>(new BrokenOutbox()));
        // The contract does not promise a 500, so the usual client would complain.
        using var client = new HttpClient { BaseAddress = api.Client.BaseAddress };
        var (alice, bob) = (User.Create(), User.Create());
        await cluster.StorePeopleAsync();

        using var broken = await cluster.CallAsync(HttpMethod.Post, Route, alice, new { user_id = bob.Id }, client: client);

        Assert.Equal(HttpStatusCode.InternalServerError, broken.StatusCode);
        Assert.Equal(0, await cluster.CountAsync($"messaging.conversations WHERE created_by = '{alice.Id}'"));
        Assert.Equal(0, await cluster.CountAsync($"messaging.conversation_members WHERE user_id = '{alice.Id}'"));
        await OpenedAsync(alice, bob, HttpStatusCode.Created);
        await AssertStoredOnceAsync(alice, bob);
    }

    private Task<HttpResponseMessage> OpenAsync(User? caller, User peer, RoleHost? api = null) =>
        cluster.CallAsync(HttpMethod.Post, Route, caller, new { user_id = peer.Id }, api: api);

    private async Task<JsonElement> OpenedAsync(User caller, User peer, HttpStatusCode expected)
    {
        using var response = await OpenAsync(caller, peer);
        Assert.Equal(expected, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    /// <summary>As in data-model §2.2.</summary>
    private static string Key(User one, User other) =>
        string.Join(':', new[] { $"{one.Id}", $"{other.Id}" }.Order(StringComparer.Ordinal));

    private static void AssertPerson(User expected, JsonElement person)
    {
        Assert.Equal(expected.Id, person.GetProperty("id").GetGuid());
        Assert.Equal(expected.Username, person.GetProperty("username").GetString());
        Assert.Equal($"Person {expected.Id.ToString()[^4..]}", person.GetProperty("display_name").GetString());
        Assert.False(person.GetProperty("deleted").GetBoolean());
    }

    private static async Task AssertOneCreatedAsync(HttpResponseMessage[] answers)
    {
        var ids = new HashSet<Guid>();
        foreach (var answer in answers)
        {
            Assert.True(answer.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{answer.StatusCode}");
            ids.Add((await FLOW_F02_SendAcrossGateways.ReadAsync(answer)).GetProperty("id").GetGuid());
        }

        Assert.Single(ids);
        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Created);
        Array.ForEach(answers, answer => answer.Dispose());
    }

    /// <summary>One conversation with exactly these two members and one event.</summary>
    private async Task AssertStoredOnceAsync(User one, User other) => Assert.Equal(
        $"1 2 1 {Key(one, other)}",
        await cluster.QueryAsync<string>($"""
            WITH c AS (SELECT c.* FROM messaging.conversations c
                        WHERE kind = 'direct'
                          AND EXISTS (SELECT FROM messaging.conversation_members WHERE conversation_id = c.id AND user_id = '{one.Id}')
                          AND EXISTS (SELECT FROM messaging.conversation_members WHERE conversation_id = c.id AND user_id = '{other.Id}'))
            SELECT concat_ws(' ', count(*),
              (SELECT count(*) FROM messaging.conversation_members WHERE conversation_id IN (SELECT id FROM c) AND role = 'member'),
              (SELECT count(*) FROM platform.outbox_events
                WHERE aggregate_id IN (SELECT id FROM c) AND type = 'chatcore.messaging.conversation.created.v1'
                  AND payload ->> 'kind' = 'direct' AND jsonb_array_length(payload -> 'member_ids') = 2),
              min(direct_key)) FROM c
            """));

    /// <summary>Has no permit left for a new conversation; just before it says so, something happens.</summary>
    private sealed class RefusingLimiter(Func<Task> meanwhile) : IRateLimiter
    {
        public async ValueTask<RateLimitDecision> AcquireAsync(
            IReadOnlyList<RateLimitKey> keys, CancellationToken cancellationToken)
        {
            if (keys.All(key => key.Scope is not RateLimitScope.CreateDirectPerUser))
            {
                return default;
            }

            await meanwhile();
            return new RateLimitDecision(RateLimitScope.CreateDirectPerUser, TimeSpan.FromMinutes(2));
        }

        public ValueTask ReturnAsync(RateLimitKey key, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class BrokenOutbox : IOutboxWriter
    {
        public Task AddAsync(OutboxEvent outboxEvent, DbTransaction transaction, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The test wants this to fail");
    }
}
