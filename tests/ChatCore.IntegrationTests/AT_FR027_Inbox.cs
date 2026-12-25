using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>FR-027, BR-013, ADR-0009: the conversation list with which a client also finds out what it has missed.</summary>
public sealed class AT_FR027_Inbox(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_conversations_orders_them_by_activity_with_pinned_ones_on_top()
    {
        var alice = User.Create();
        var ids = await CreateAsync(alice, 6);
        await PinAsync(alice, ids[1]);
        await PinAsync(alice, ids[3]);

        var page = await ReadAsync(alice);

        // The later ones were active last; of the pinned ones as well.
        Assert.Equal([ids[3], ids[1], ids[5], ids[4], ids[2], ids[0]], Ids(page));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next_cursor").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, page.GetProperty("items")[0].GetProperty("me").GetProperty("pinned_at").ValueKind);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(100)]
    public async Task Given_pages_of_any_size_visits_every_conversation_once(int limit)
    {
        var alice = User.Create();
        var ids = await CreateAsync(alice, 14);
        await PinAsync(alice, ids[2]);
        await PinAsync(alice, ids[5]);
        // Equal times must not hide or repeat one.
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversations SET last_activity_at = '2026-01-01T00:00:00Z'
             WHERE id IN ('{ids[7]}', '{ids[8]}', '{ids[9]}', '{ids[10]}')
            """);
        var expected = Ids(await ReadAsync(alice, "limit=100"));

        var visited = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await ReadAsync(alice, $"limit={limit}" + (cursor is null ? "" : $"&cursor={cursor}"));
            Assert.True(page.GetProperty("items").GetArrayLength() <= limit);
            visited.AddRange(Ids(page));
            cursor = page.GetProperty("next_cursor").GetString();
        }
        while (cursor is not null && visited.Count < 50);

        Assert.Equal(14, visited.Distinct().Count());
        Assert.Equal(expected, visited);
    }

    [Fact]
    public async Task BR013_unread_follows_the_read_pointer_and_sending_reads_for_the_sender()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        for (var message = 0; message < 3; message++)
        {
            (await cluster.SendAsync(alice, conversation, $"text {message}")).Dispose();
        }

        var forAlice = Single(await ReadAsync(alice));
        var forBob = Single(await ReadAsync(bob));

        Assert.Equal(0, Unread(forAlice));
        Assert.Equal(3, Unread(forBob));
        Assert.Equal(3, forBob.GetProperty("head").GetProperty("last_seq").GetInt64());
        Assert.Equal("text 2", forBob.GetProperty("last_message").GetProperty("fallback").GetString());
        // SEC-021 also here.
        Assert.Equal(JsonValueKind.Null, forBob.GetProperty("last_message").GetProperty("client_msg_id").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, forAlice.GetProperty("last_message").GetProperty("client_msg_id").ValueKind);
    }

    [Theory]
    // last_seq, joined, left, read → unread, visible last seq
    [InlineData(10, 0, null, 4, 6, 10)]
    [InlineData(10, 7, null, 0, 3, 10)] // A new member has not missed what came before.
    [InlineData(10, 0, 6, 4, 2, 6)] // A former member does not miss what came after.
    [InlineData(10, 0, 6, 6, 0, 6)]
    [InlineData(10, 10, null, 0, 0, 10)] // Nothing to read yet, and no message to show.
    public async Task Unread_and_last_message_stay_inside_the_read_window(
        int last, int joined, int? left, int read, int unread, int visible)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        for (var message = 1; message <= last; message++)
        {
            (await cluster.SendAsync(alice, conversation, $"text {message}")).Dispose();
        }

        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversation_members
               SET joined_at_seq = {joined}, left_at_seq = {left?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "NULL"},
                   left_at = {(left is null ? "NULL" : "now() - interval '1 hour'")},
                   last_delivered_seq = {read}, last_read_seq = {read}
             WHERE conversation_id = '{conversation}' AND user_id = '{bob.Id}'
            """);

        var item = Single(await ReadAsync(bob));

        Assert.Equal(unread, Unread(item));
        Assert.Equal(visible, item.GetProperty("head").GetProperty("last_seq").GetInt64());
        if (visible > joined)
        {
            Assert.Equal($"text {visible}", item.GetProperty("last_message").GetProperty("fallback").GetString());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, item.GetProperty("last_message").ValueKind);
        }

        if (left is not null)
        {
            // When the conversation was last active is not the business of a former member.
            var active = item.GetProperty("last_activity_at").GetDateTimeOffset();
            Assert.InRange(TimeProvider.System.GetUtcNow() - active, TimeSpan.FromMinutes(59), TimeSpan.FromMinutes(62));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("now() + interval '1 hour'")]
    [InlineData("now() - interval '1 hour'")]
    [InlineData("'infinity'")]
    public async Task Archived_conversation_is_in_the_archive_whether_it_is_muted_or_not(string? mutedUntil)
    {
        // Only archived_at decides. Bringing a conversation back on a new message (BR-030) is a change made at that
        // moment, by STORY-0207; it cannot be worked out later, when the mute may have changed.
        var alice = User.Create();
        var ids = await CreateAsync(alice, 2);
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET muted_until = {mutedUntil ?? "NULL"} WHERE user_id = '{alice.Id}';
            UPDATE messaging.conversation_members SET archived_at = '2020-01-01T00:00:00Z'
             WHERE user_id = '{alice.Id}' AND conversation_id = '{ids[0]}'
            """);

        Assert.Equal([ids[1]], Ids(await ReadAsync(alice)));
        var archived = await ReadAsync(alice, "filter=archived");
        Assert.Equal([ids[0]], Ids(archived));
        if (mutedUntil == "'infinity'")
        {
            Assert.Equal("infinity", archived.GetProperty("items")[0].GetProperty("me").GetProperty("muted_until").GetString());
        }
    }

    [Fact]
    public async Task ADR0009_sync_has_a_limit_per_user_that_other_parameters_do_not_avoid()
    {
        await using var api = cluster.Start(
            "api", ("RateLimits:SyncPerUser:Permits", "5"), ("RateLimits:SyncPerUser:Seconds", "3600"));
        var (alice, bob) = (User.Create(), User.Create());
        for (var limit = 1; limit <= 5; limit++)
        {
            using var allowed = await cluster.GetAsync(alice, $"/v1/sync/inbox?limit={limit}", api);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var rejected = await cluster.GetAsync(alice, "/v1/sync/inbox?limit=5", api); // Also the same page again.
        using var other = await cluster.GetAsync(bob, "/v1/sync/inbox", api);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Theory]
    [InlineData("pending", "requests")]
    [InlineData("accepted", "main")]
    [InlineData("declined", null)]
    public async Task Message_requests_have_a_list_of_their_own(string state, string? filter)
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        await cluster.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET request_state = '{state}' WHERE user_id = '{alice.Id}'");

        foreach (var candidate in (string[])["main", "archived", "requests"])
        {
            Assert.Equal(
                candidate == filter ? [conversation] : [], Ids(await ReadAsync(alice, $"filter={candidate}")));
        }
    }

    [Fact]
    public async Task Shows_only_own_conversations_of_the_workspace_that_are_not_archived_for_everyone()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await cluster.CreateConversationAsync(bob.Id);
        var elsewhere = await cluster.CreateConversationAsync(alice.Id);
        var closed = await cluster.CreateConversationAsync(alice.Id);
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversations SET workspace_id = gen_random_uuid() WHERE id = '{elsewhere}';
            UPDATE messaging.conversations SET status = 'archived' WHERE id = '{closed}'
            """);

        Assert.Empty(Ids(await ReadAsync(alice)));
        using var anonymous = await cluster.GetAsync(null, "/v1/sync/inbox");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task FM08_a_page_is_one_query_however_long_it_is()
    {
        var alice = User.Create();
        await CreateAsync(alice, 60);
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
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/sync/inbox?limit=60");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", alice.Token);
        request.Headers.Add("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");

        using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(60, Ids(await FLOW_F02_SendAcrossGateways.ReadAsync(response)).Length);
        Assert.Single(statements, text => text.Contains("messaging.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ADR0026_a_message_sent_just_before_the_request_is_always_in_the_page()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        Assert.Equal(0, Unread(Single(await ReadAsync(alice))));

        // The same user asks for the same page again and again, far more often than every two seconds (OQ-028).
        for (var seq = 1; seq <= 20; seq++)
        {
            using var sent = await cluster.SendAsync(bob, conversation, $"text {seq}");
            Assert.Equal(HttpStatusCode.Created, sent.StatusCode);

            var item = Single(await ReadAsync(alice));

            Assert.Equal(seq, item.GetProperty("head").GetProperty("last_seq").GetInt64());
            Assert.Equal($"text {seq}", item.GetProperty("last_message").GetProperty("fallback").GetString());
            Assert.Equal(seq, Unread(item));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Answers_quickly_without_Valkey(bool hangs)
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var address = hangs ? $"127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}" : "127.0.0.1:1";
        await using var api = cluster.Start("api", ("Redis:Configuration", $"{address},connectTimeout=300"));
        var alice = User.Create();
        await CreateAsync(alice, 2);
        (await cluster.GetAsync(User.Create(), "/v1/sync/inbox", api)).Dispose(); // Warm-up, not measured.
        var watch = Stopwatch.StartNew();

        using var response = await cluster.GetAsync(alice, "/v1/sync/inbox", api);

        // Clients without a WebSocket poll this endpoint (FM-13), so it must not depend on Valkey, data_epoch included.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(2, Ids(page).Length);
        Assert.Equal(1, page.GetProperty("data_epoch").GetInt32());
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1.5));
    }

    [Fact]
    public async Task Cursor_works_only_unchanged_and_only_for_its_user_and_list()
    {
        var (alice, bob) = (User.Create(), User.Create());
        await CreateAsync(alice, 3);
        await CreateAsync(bob, 3);
        var cursor = (await ReadAsync(alice, "limit=1")).GetProperty("next_cursor").GetString()!;
        var middle = cursor.Length / 2;
        var changed = cursor[..middle] + (cursor[middle] == 'A' ? 'B' : 'A') + cursor[(middle + 1)..];

        await AssertInvalidAsync(alice, $"cursor={changed}", "/cursor");
        await AssertInvalidAsync(alice, "cursor=nonsense", "/cursor");
        // The same bytes written differently: one page has one cursor.
        await AssertInvalidAsync(alice, $"cursor={cursor.Insert(middle, "%20")}", "/cursor");
        await AssertInvalidAsync(alice, $"cursor={cursor}%0A", "/cursor");
        await AssertInvalidAsync(alice, $"cursor={new string('A', 600)}", "/cursor");
        await AssertInvalidAsync(bob, $"cursor={cursor}", "/cursor");
        await AssertInvalidAsync(alice, $"filter=archived&cursor={cursor}", "/cursor");
        await AssertInvalidAsync(alice, "limit=0", "/limit");
        await AssertInvalidAsync(alice, "limit=101", "/limit");
        await AssertInvalidAsync(alice, "filter=other", "/filter");
        Assert.Matches("^[A-Za-z0-9_-]+$", cursor);
    }

    private async Task AssertInvalidAsync(User reader, string query, string field)
    {
        using var response = await cluster.GetAsync(reader, $"/v1/sync/inbox?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    private async Task<JsonElement> ReadAsync(User reader, string query = "")
    {
        using var response = await cluster.GetAsync(reader, $"/v1/sync/inbox?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    /// <summary>Conversations whose last activity is one minute apart, the last one being the most recent.</summary>
    private async Task<Guid[]> CreateAsync(User member, int count)
    {
        var ids = new List<Guid>();
        for (var index = 0; index < count; index++)
        {
            ids.Add(await cluster.CreateConversationAsync(member.Id));
            await cluster.ExecuteAsync($"""
                UPDATE messaging.conversations
                   SET last_activity_at = '2026-06-01T00:00:00Z'::timestamptz + {index} * interval '1 minute'
                 WHERE id = '{ids[^1]}'
                """);
        }

        return [.. ids];
    }

    private Task PinAsync(User member, Guid conversation) => cluster.ExecuteAsync($"""
        UPDATE messaging.conversation_members SET pinned_at = now()
         WHERE user_id = '{member.Id}' AND conversation_id = '{conversation}'
        """);

    private static Guid[] Ids(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid())];

    private static JsonElement Single(JsonElement page) => Assert.Single(page.GetProperty("items").EnumerateArray());

    private static long Unread(JsonElement item) => item.GetProperty("me").GetProperty("unread_count").GetInt64();
}
