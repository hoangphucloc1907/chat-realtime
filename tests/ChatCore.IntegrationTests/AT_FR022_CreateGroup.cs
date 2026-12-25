using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Outbox;
using ChatCore.Platform.Results;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>FR-022, BR-005, INV-16, INV-22: creating a group (flow F18).</summary>
public sealed class AT_FR022_CreateGroup(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_a_name_and_people_the_creator_is_owner_and_everyone_sees_the_system_message()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());

        var group = await CreatedAsync(alice, "Nhóm du lịch 🏖️", [bob.Id, carol.Id]);

        var id = group.GetProperty("id").GetGuid();
        Assert.Equal("group", group.GetProperty("kind").GetString());
        Assert.Equal("Nhóm du lịch 🏖️", group.GetProperty("title").GetString());
        Assert.Equal(3, group.GetProperty("member_count").GetInt32());
        Assert.Equal(1, group.GetProperty("head").GetProperty("last_seq").GetInt64());
        Assert.Equal(1, group.GetProperty("head").GetProperty("membership_version").GetInt64());
        Assert.Equal("owner", group.GetProperty("me").GetProperty("role").GetString());
        foreach (var (person, role, unread) in new[] { (alice, "owner", 0), (bob, "member", 1), (carol, "member", 1) })
        {
            var item = await InboxItemAsync(person);
            Assert.Equal(id, item.GetProperty("id").GetGuid());
            Assert.Equal(role, item.GetProperty("me").GetProperty("role").GetString());
            Assert.Equal(unread, item.GetProperty("me").GetProperty("unread_count").GetInt64()); // BR-013

            var message = Assert.Single(await HistoryAsync(person, id));
            Assert.Equal(1, message.GetProperty("seq").GetInt64());
            Assert.Equal("system.group_created", message.GetProperty("type").GetString());
            Assert.Equal(alice.Id, message.GetProperty("sender_id").GetGuid());
            Assert.Equal(JsonValueKind.Null, message.GetProperty("client_msg_id").ValueKind);
            Assert.Equal("The group \"Nhóm du lịch 🏖️\" was created", message.GetProperty("fallback").GetString());
            var block = message.GetProperty("content")[0];
            Assert.Equal("system", block.GetProperty("type").GetString());
            Assert.Equal("group_created", block.GetProperty("event").GetString());
            Assert.Equal(alice.Id, block.GetProperty("actor_id").GetGuid());
            Assert.Equal("Nhóm du lịch 🏖️", block.GetProperty("data").GetProperty("title").GetString());
        }

        // The answer is what a sync returns, so a client may store it as it is.
        Assert.True(JsonElement.DeepEquals(group, await InboxItemAsync(alice)), group.GetRawText());
    }

    [Fact]
    public async Task INV16_there_is_exactly_one_owner_also_when_the_creator_is_in_the_list()
    {
        var (alice, bob) = (User.Create(), User.Create());

        var group = await CreatedAsync(alice, "x", [bob.Id, alice.Id]);

        var id = group.GetProperty("id").GetGuid();
        Assert.Equal(2, group.GetProperty("member_count").GetInt32());
        Assert.Equal(2, await CountAsync($"messaging.conversation_members WHERE conversation_id = '{id}'"));
        Assert.Equal(1, await CountAsync(
            $"messaging.conversation_members WHERE conversation_id = '{id}' AND role = 'owner' AND user_id = '{alice.Id}'"));
    }

    [Fact]
    public async Task Members_on_every_gateway_get_the_system_message_in_realtime()
    {
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var phoneOfAlice = await RealtimeClient.ConnectAsync(cluster.Gateway2, alice.OnAnotherDevice());
        await using var deviceOfAlice = await RealtimeClient.ConnectAsync(cluster.Gateway2, alice);
        await using var outsiderSocket = await RealtimeClient.ConnectAsync(cluster.Gateway1, outsider);

        var group = await CreatedAsync(alice, "x", [bob.Id]);

        foreach (var (person, socket) in new[] { (bob, bobSocket), (alice, phoneOfAlice) })
        {
            var frame = await socket.ReceiveAsync();
            Assert.Equal("message.new", frame.GetProperty("type").GetString());
            var message = frame.GetProperty("data").GetProperty("message");
            Assert.Equal(group.GetProperty("id").GetGuid(), message.GetProperty("conversation_id").GetGuid());
            Assert.Equal(1, message.GetProperty("seq").GetInt64());
            Assert.Equal("system.group_created", message.GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Null, message.GetProperty("client_msg_id").ValueKind); // Nobody sent it (ADR-0028).
            // Applying the event gives the same as reloading, also on the second device of the creator.
            var reloaded = Assert.Single(await HistoryAsync(person, group.GetProperty("id").GetGuid()));
            Assert.True(JsonElement.DeepEquals(reloaded, message), message.GetRawText());
        }

        Assert.Empty(await deviceOfAlice.DrainAsync()); // It has the answer to its request.
        Assert.Empty(await outsiderSocket.DrainAsync());
    }

    [Fact]
    public async Task BR005_a_group_has_at_most_500_members_including_the_owner()
    {
        var alice = User.Create();
        var others = Enumerable.Range(0, 500).Select(_ => User.Create().Id).ToArray();

        var largest = await CreatedAsync(alice, "x", others[..499]);
        using var tooLarge = await CreateAsync(alice, "x", others);

        Assert.Equal(500, largest.GetProperty("member_count").GetInt32());
        Assert.Equal(500, await CountAsync(
            $"messaging.conversation_members WHERE conversation_id = '{largest.GetProperty("id").GetGuid()}'"));
        await AssertInvalidAsync(tooLarge, "/member_ids", "too_many");
        Assert.Equal(1, await GroupsOfAsync(alice));
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("unverified")]
    [InlineData("locked")]
    [InlineData("pending_deletion")]
    [InlineData("deleted")]
    public async Task Person_who_is_not_active_is_named_and_no_group_is_created(string state)
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:CreateGroupPerUser:Permits", "1"), ("RateLimits:CreateGroupPerUser:Seconds", "3600"));
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        if (state == "unknown")
        {
            carol = new User(Cluster.NewId(), Cluster.NewId());
        }
        else
        {
            await cluster.SetStatusAsync(carol, state);
        }

        using var response = await CreateAsync(alice, "x", [alice.Id, bob.Id, carol.Id], api: api);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
        Assert.Equal("/member_ids/2", error.GetProperty("pointer").GetString());
        Assert.Equal("cannot_add", error.GetProperty("code").GetString());
        Assert.Equal("This person cannot be added.", error.GetProperty("detail").GetString()); // Not why.
        Assert.Equal(0, await GroupsOfAsync(alice));
        await CreatedAsync(alice, "x", [bob.Id], api: api); // The refusal did not use up the limit.
    }

    [Fact]
    public async Task Repeated_request_gets_the_first_answer_also_when_a_member_has_been_suspended_since()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var key = Cluster.NewId().ToString();
        var first = await CreatedAsync(alice, "x", [bob.Id], key);
        await cluster.SetStatusAsync(bob, "locked");

        var second = await CreatedAsync(alice, "x", [bob.Id], key);

        Assert.True(JsonElement.DeepEquals(first, second));
    }

    [Fact]
    public async Task Repeat_that_finds_a_member_suspended_after_its_twin_gets_the_answer_of_the_twin()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var key = Cluster.NewId().ToString();
        JsonElement? first = null;
        // After the first look for an earlier answer and before the accounts are read, the twin is carried out.
        await using var api = cluster.Start("api", services => services.AddSingleton<IUserDirectory>(new InterruptedDirectory(
            cluster.Api.Services.GetRequiredService<IUserDirectory>(),
            async () =>
            {
                first = await CreatedAsync(alice, "x", [bob.Id], key);
                await cluster.SetStatusAsync(bob, "locked");
            })));

        var second = await CreatedAsync(alice, "x", [bob.Id], key, api);

        Assert.True(JsonElement.DeepEquals(first!.Value, second));
        Assert.Equal(1, await GroupsOfAsync(alice));
    }

    [Fact]
    public async Task Next_message_continues_with_seq_2_and_nobody_can_send_the_system_type()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var id = (await CreatedAsync(alice, "x", [bob.Id])).GetProperty("id").GetGuid();

        using var forged = await cluster.SendBodyAsync(alice, id, new
        {
            client_msg_id = Cluster.NewId(),
            type = "system.group_created",
            content = new[] { new { type = "system", @event = "group_created", actor_id = bob.Id, data = new { title = "x" } } },
        });
        using var sent = await cluster.SendAsync(bob, id, "hello");

        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Assert.Equal([1, 2], (await HistoryAsync(alice, id)).Select(message => message.GetProperty("seq").GetInt64()));
    }

    [Fact]
    public async Task People_who_are_not_in_the_group_can_neither_read_nor_write_nor_see_it()
    {
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());
        var id = (await CreatedAsync(alice, "x", [bob.Id])).GetProperty("id").GetGuid();

        using var history = await cluster.GetAsync(outsider, $"/v1/conversations/{id}/messages?after_seq=0");
        using var send = await cluster.SendAsync(outsider, id, "hello");
        using var inbox = await cluster.GetAsync(outsider, "/v1/sync/inbox");
        using var anonymous = await SendAsync(null, JsonContent.Create(new { title = "x", member_ids = Array.Empty<Guid>() }));

        Assert.Equal(HttpStatusCode.NotFound, history.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, send.StatusCode);
        Assert.Equal(0, (await FLOW_F02_SendAcrossGateways.ReadAsync(inbox)).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(1, await cluster.LastSeqAsync(id));
    }

    [Theory]
    [InlineData("""{"member_ids": []}""", "/title", "required")]
    [InlineData("""{"title": null, "member_ids": []}""", "/title", "required")]
    [InlineData("""{"title": " \t ", "member_ids": []}""", "/title", "required")]
    [InlineData("""{"title": "a\nb", "member_ids": []}""", "/title", "invalid_value")]
    [InlineData("""{"title": "a\u0000b", "member_ids": []}""", "/title", "invalid_value")]
    [InlineData("""{"title": "x"}""", "/member_ids", "required")]
    [InlineData(
        """{"title": "x", "member_ids": ["0193b0d1-1111-7aaa-8bbb-ccccdddd0001", "0193b0d1-1111-7aaa-8bbb-ccccdddd0001"]}""",
        "/member_ids",
        "duplicate")]
    public async Task Invalid_field_is_reported_by_name(string body, string field, string code)
    {
        using var response = await SendAsync(User.Create(), Json(body));

        await AssertInvalidAsync(response, field, code);
    }

    [Theory]
    [InlineData("""{"title": "a\ud800b", "member_ids": []}""")]
    [InlineData("""{"title": 5, "member_ids": []}""")]
    [InlineData("""{"title": "x", "member_ids": [null]}""")]
    [InlineData("""{"title": "x", "member_ids": ["bob"]}""")]
    [InlineData("""{"title": "x", "member_ids": "0193b0d1-1111-7aaa-8bbb-ccccdddd0001"}""")]
    [InlineData("[]")]
    public async Task Value_of_the_wrong_kind_is_a_bad_request(string body)
    {
        using var response = await SendAsync(User.Create(), Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Name_has_1_to_100_characters_without_the_space_around_it()
    {
        var alice = User.Create();
        var longest = string.Concat(Enumerable.Repeat("😀", 100)); // 200 UTF-16 units, 100 characters.

        var group = await CreatedAsync(alice, $"  {longest} ", []);
        using var tooLong = await CreateAsync(alice, longest + "x", []);

        Assert.Equal(longest, group.GetProperty("title").GetString());
        Assert.Equal(1, group.GetProperty("member_count").GetInt32());
        await AssertInvalidAsync(tooLong, "/title", "too_long");
    }

    [Fact]
    public async Task Repeated_request_gets_the_first_answer_and_creates_no_second_group()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var key = Cluster.NewId().ToString();
        var first = await CreatedAsync(alice, "x", [bob.Id, carol.Id], key);
        (await cluster.SendAsync(bob, first.GetProperty("id").GetGuid(), "meanwhile")).Dispose();

        // Written differently, but the same request.
        var second = await CreatedAsync(alice, " x", [carol.Id, bob.Id], key);

        Assert.True(JsonElement.DeepEquals(first, second), second.GetRawText());
        Assert.Equal(1, await GroupsOfAsync(alice));
        Assert.Equal(3, await CountAsync($"platform.outbox_events WHERE aggregate_id = '{first.GetProperty("id").GetGuid()}' AND payload->>'seq' IS DISTINCT FROM '2'"));
    }

    [Fact]
    public async Task Requests_with_one_key_at_the_same_time_create_one_group()
    {
        for (var round = 0; round < 10; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());
            var key = Cluster.NewId().ToString();

            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            {
                using var response = await CreateAsync(alice, "x", [bob.Id], key);
                return (response.StatusCode, Body: await FLOW_F02_SendAcrossGateways.ReadAsync(response));
            }));

            var created = answers.Where(answer => answer.StatusCode == HttpStatusCode.Created).ToArray();
            Assert.NotEmpty(created);
            Assert.Single(created.Select(answer => answer.Body.GetProperty("id").GetGuid()).Distinct());
            Assert.All(answers.Except(created), answer =>
            {
                Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
                Assert.Equal("request_in_progress", answer.Body.GetProperty("code").GetString());
            });
            Assert.Equal(1, await GroupsOfAsync(alice));
        }
    }

    [Fact]
    public async Task Repeats_of_a_finished_request_do_not_get_in_the_way_of_each_other()
    {
        for (var round = 0; round < 10; round++)
        {
            var alice = User.Create();
            var key = Cluster.NewId().ToString();
            var first = await CreatedAsync(alice, "x", [], key);

            var repeated = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => CreatedAsync(alice, "x", [], key)));

            Assert.All(repeated, group => Assert.True(JsonElement.DeepEquals(first, group)));
        }
    }

    [Fact]
    public async Task Key_belongs_to_one_request_of_one_user_for_24_hours()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var key = Cluster.NewId().ToString();
        var first = await CreatedAsync(alice, "x", [], key);

        using var otherTitle = await CreateAsync(alice, "y", [], key);
        using var otherMembers = await CreateAsync(alice, "x", [bob.Id], key);
        var ofBob = await CreatedAsync(bob, "x", [], key);
        await cluster.ExecuteAsync(
            $"UPDATE platform.idempotency_keys SET expires_at = now() - interval '1 second' WHERE user_id = '{alice.Id}'");
        var afterwards = await CreatedAsync(alice, "y", [], key);
        var again = await CreatedAsync(alice, "y", [], key);

        foreach (var reused in (HttpResponseMessage[])[otherTitle, otherMembers])
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
            Assert.Equal("idempotency_key_reused", await CodeAsync(reused));
        }

        Assert.Equal(3, new[] { first, ofBob, afterwards }.Select(group => group.GetProperty("id").GetGuid()).Distinct().Count());
        Assert.Equal(afterwards.GetProperty("id").GetGuid(), again.GetProperty("id").GetGuid());
        Assert.Equal(2, await GroupsOfAsync(alice));
        Assert.InRange(
            await CountAsync($"""
                platform.idempotency_keys WHERE user_id = '{alice.Id}' AND expires_at > now() + interval '23 hours'
                 AND expires_at <= now() + interval '24 hours'
                """),
            1,
            1);
    }

    [Theory]
    [InlineData("k", 7)]
    [InlineData("k", 129)]
    [InlineData("😀", 4)] // 8 UTF-16 units, but 4 characters for PostgreSQL.
    [InlineData("é", 10)]
    [InlineData("a b", 4)]
    public async Task Key_with_a_wrong_length_or_characters_is_refused(string character, int count)
    {
        // By default the client refuses to send other characters than ASCII, but the server reads UTF-8.
        using var handler = new SocketsHttpHandler { RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8 };
        using var client = new HttpClient(handler) { BaseAddress = cluster.Api.Client.BaseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/conversations/groups");
        request.Content = JsonContent.Create(new { title = "x", member_ids = Array.Empty<Guid>() });
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", User.Create().Token);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", string.Concat(Enumerable.Repeat(character, count)));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("idempotency_key_invalid", await CodeAsync(response));
    }

    [Fact]
    public async Task Without_a_key_every_request_creates_a_group()
    {
        var alice = User.Create();

        var first = await CreatedAsync(alice, "x", []);
        var second = await CreatedAsync(alice, "x", []);

        Assert.NotEqual(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task INV22_group_members_message_events_and_key_are_stored_together_or_not_at_all()
    {
        // Fails at the last event, when everything else has been written.
        await using var api = cluster.Start("api", services => services.AddSingleton<IOutboxWriter>(
            _ => new BrokenOutbox()));
        var alice = User.Create();
        var key = Cluster.NewId().ToString();

        await CreateOnBrokenServerAsync(api, alice, key);

        Assert.Equal(0, await GroupsOfAsync(alice));
        Assert.Equal(0, await CountAsync($"messaging.conversation_members WHERE user_id = '{alice.Id}'"));
        Assert.Equal(0, await CountAsync($"messaging.messages WHERE sender_id = '{alice.Id}'"));
        // The client tries again with the same key.
        await CreatedAsync(alice, "x", [], key);
        Assert.Equal(1, await GroupsOfAsync(alice));
    }

    [Fact]
    public async Task Writes_the_three_events_of_the_catalogue()
    {
        var (alice, bob) = (User.Create(), User.Create());

        var id = (await CreatedAsync(alice, "x", [bob.Id])).GetProperty("id").GetGuid();

        var created = await EventAsync(id, "chatcore.messaging.conversation.created.v1");
        Assert.Equal("group", created.GetProperty("kind").GetString());
        Assert.Equal(alice.Id, created.GetProperty("created_by").GetGuid());
        Assert.Equal([alice.Id, bob.Id], created.GetProperty("member_ids").EnumerateArray().Select(member => member.GetGuid()));
        var added = await EventAsync(id, "chatcore.messaging.member.added.v1");
        Assert.Equal([alice.Id, bob.Id], added.GetProperty("user_ids").EnumerateArray().Select(member => member.GetGuid()));
        Assert.Equal(alice.Id, added.GetProperty("added_by").GetGuid());
        Assert.Equal(1, added.GetProperty("seq").GetInt64());
        Assert.Equal(1, added.GetProperty("membership_version").GetInt64());
        var message = await EventAsync(id, "chatcore.messaging.message.created.v1");
        Assert.Equal("system.group_created", message.GetProperty("type").GetString());
        Assert.Equal(1, message.GetProperty("seq").GetInt64());
        Assert.Equal(1, message.GetProperty("membership_version").GetInt64());
        Assert.Equal(3, await CountAsync($"platform.outbox_events WHERE aggregate_id = '{id}' AND workspace_id = '{Cluster.WorkspaceId}'"));
    }

    [Fact]
    public async Task System_message_passes_the_hooks_and_one_of_them_can_refuse_the_group()
    {
        var hook = new RefusingHook();
        await using var api = cluster.Start("api", services => services.AddSingleton<IBeforePersistHook>(hook));
        var alice = User.Create();

        using var response = await CreateAsync(alice, "x", [], api: api);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(PrincipalKinds.System, hook.Sender);
        Assert.Equal(0, await GroupsOfAsync(alice));
    }

    [Fact]
    public async Task BR025_creating_groups_is_limited_per_user_and_repeated_requests_do_not_count()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:CreateGroupPerUser:Permits", "2"), ("RateLimits:CreateGroupPerUser:Seconds", "3600"));
        var alice = User.Create();
        var key = Cluster.NewId().ToString();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await CreatedAsync(alice, "x", [], key, api);
        }

        await CreatedAsync(alice, "y", [], api: api);
        using var rejected = await CreateAsync(alice, "z", [], api: api);
        await CreatedAsync(User.Create(), "x", [], api: api);
        // The answer to the first request may have been lost, also to the last one within the limit.
        await CreatedAsync(alice, "x", [], key, api);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
        Assert.Equal(2, await GroupsOfAsync(alice));
    }

    [Fact]
    public async Task BR025_failed_attempts_do_not_count()
    {
        var outbox = new BrokenOutbox();
        await using var api = cluster.Start(
            "api",
            services => services.AddSingleton<IOutboxWriter>(outbox),
            ("RateLimits:CreateGroupPerUser:Permits", "2"),
            ("RateLimits:CreateGroupPerUser:Seconds", "3600"));
        var alice = User.Create();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await CreateOnBrokenServerAsync(api, alice);
        }

        outbox.IsRepaired = true;

        await CreatedAsync(alice, "x", [], api: api);
    }

    [Fact]
    public async Task Repeated_request_gets_the_first_answer_also_when_a_hook_would_refuse_it_now()
    {
        await using var strict = cluster.Start(
            "api", services => services.AddSingleton<IBeforePersistHook>(new RefusingHook()));
        var alice = User.Create();
        var key = Cluster.NewId().ToString();
        var first = await CreatedAsync(alice, "x", [], key);

        var second = await CreatedAsync(alice, "x", [], key, strict);

        Assert.True(JsonElement.DeepEquals(first, second));
    }

    private async Task<JsonElement> CreatedAsync(
        User creator, string title, Guid[] members, string? key = null, RoleHost? api = null)
    {
        using var response = await CreateAsync(creator, title, members, key, api);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private Task<HttpResponseMessage> CreateAsync(
        User creator, string title, Guid[] members, string? key = null, RoleHost? api = null) =>
        SendAsync(creator, JsonContent.Create(new { title, member_ids = members }), key, api);

    /// <summary>With a client of its own: the contract does not promise a 500, so the usual client would complain.</summary>
    private async Task CreateOnBrokenServerAsync(RoleHost api, User creator, string? key = null)
    {
        using var client = new HttpClient { BaseAddress = api.Client.BaseAddress };
        using var content = JsonContent.Create(new { title = "x", member_ids = Array.Empty<Guid>() });
        using var response = await SendAsync(creator, content, key, client: client);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(
        User? creator, HttpContent content, string? key = null, RoleHost? api = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/conversations/groups");
        request.Content = content;
        if (creator is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", creator.Token);
        }

        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await (client ?? (api ?? cluster.Api).Client).SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private async Task<JsonElement> InboxItemAsync(User reader)
    {
        using var response = await cluster.GetAsync(reader, "/v1/sync/inbox");
        var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        return Assert.Single(page.GetProperty("items").EnumerateArray());
    }

    private async Task<JsonElement[]> HistoryAsync(User reader, Guid conversation)
    {
        using var response = await cluster.GetAsync(reader, $"/v1/conversations/{conversation}/messages?after_seq=0");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items").EnumerateArray()];
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response, string field, string code)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
        Assert.Equal(field, error.GetProperty("pointer").GetString());
        Assert.Equal(code, error.GetProperty("code").GetString());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString();

    private Task<long> CountAsync(string condition) => PostgreSqlFixture.QueryAsync<long>(
        cluster.AdminConnectionString, $"SELECT count(*) FROM {condition}", TestContext.Current.CancellationToken);

    private Task<long> GroupsOfAsync(User creator) =>
        CountAsync($"messaging.conversations WHERE created_by = '{creator.Id}'");

    private async Task<JsonElement> EventAsync(Guid conversation, string type)
    {
        var payload = await PostgreSqlFixture.QueryAsync<string>(
            cluster.AdminConnectionString,
            $"SELECT payload::text FROM platform.outbox_events WHERE aggregate_id = '{conversation}' AND type = '{type}'",
            TestContext.Current.CancellationToken);
        return JsonDocument.Parse(payload!).RootElement;
    }

    private sealed class BrokenOutbox : IOutboxWriter
    {
        private int _events;

        public bool IsRepaired { get; set; }

        public Task AddAsync(OutboxEvent outboxEvent, DbTransaction transaction, CancellationToken cancellationToken) =>
            IsRepaired || ++_events % 3 != 0 ? Task.CompletedTask : throw new InvalidOperationException("The test wants this to fail");
    }

    private sealed class RefusingHook : IBeforePersistHook
    {
        public int Order => 500;

        public PrincipalKinds Sender { get; private set; }

        public ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
            MessageDraft draft, SendContext context, CancellationToken cancellationToken)
        {
            Sender = context.SenderKind;
            return ValueTask.FromResult<Result<MessageDraft>>(new Failure(FailureKind.RuleViolation, "test.refused"));
        }
    }
}
