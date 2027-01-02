using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ChatCore.Platform.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>What people do with groups, through the API.</summary>
internal static class Groups
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<Guid> CreateGroupAsync(this TestSystem system, User owner, params User[] members)
    {
        using var response = await system.CallAsync(
            HttpMethod.Post,
            "/v1/conversations/groups",
            owner,
            new { title = "x", member_ids = members.Select(member => member.Id) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// Until every message that was sent before has gone to those who are connected. Who connects afterwards gets none of
    /// them as an event, also not one that is late.
    /// </summary>
    public static async Task AllDeliveredAsync(this TestSystem system, Guid group)
    {
        var database = system.Api.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var last = await system.LastSeqAsync(group);
        var watch = Stopwatch.StartNew();
        for (var seq = 1L; seq <= last; seq++)
        {
            while (!await database.KeyExistsAsync(GatewayKeys.FanoutDone(group, seq)))
            {
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Message {seq} was not delivered.");
                await Task.Delay(20, Token);
            }
        }
    }

    public static Task<HttpResponseMessage> AddAsync(
        this TestSystem system, User? actor, Guid group, Guid[] people, string? key = null, RoleHost? api = null) =>
        system.CallAsync(HttpMethod.Post, $"/v1/conversations/{group}/members", actor, new { user_ids = people }, key, api);

    public static Task<HttpResponseMessage> RemoveAsync(
        this TestSystem system, User? actor, Guid group, Guid person, RoleHost? api = null) =>
        system.CallAsync(HttpMethod.Delete, $"/v1/conversations/{group}/members/{person}", actor, api: api);

    /// <summary>Adds people and expects that all of them are new.</summary>
    public static async Task AddedAsync(this TestSystem system, User actor, Guid group, params User[] people)
    {
        using var response = await system.AddAsync(actor, group, [.. people.Select(person => person.Id)]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(people.Select(person => person.Id), Ids(result.GetProperty("added")));
        Assert.Empty(result.GetProperty("rejected").EnumerateArray());
    }

    /// <summary>With <c>owner</c>, transfers the ownership.</summary>
    public static Task<HttpResponseMessage> ChangeRoleAsync(
        this TestSystem system, User? actor, Guid group, Guid person, string role, RoleHost? api = null) =>
        system.CallAsync(HttpMethod.Patch, $"/v1/conversations/{group}/members/{person}", actor, new { role }, api: api);

    public static async Task RoleChangedAsync(this TestSystem system, User actor, Guid group, User person, string role)
    {
        using var response = await system.ChangeRoleAsync(actor, group, person.Id, role);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public static async Task RemovedAsync(this TestSystem system, User actor, Guid group, User person)
    {
        using var response = await system.RemoveAsync(actor, group, person.Id);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>All members, from one page after the other.</summary>
    public static async Task<JsonElement[]> MembersAsync(this TestSystem system, User reader, Guid conversation) =>
        [.. (await system.MemberPagesAsync(reader, conversation, limit: 100)).SelectMany(page => page)];

    public static async Task<IReadOnlyList<JsonElement[]>> MemberPagesAsync(
        this TestSystem system, User reader, Guid conversation, int limit, Func<Task>? betweenPages = null)
    {
        var pages = new List<JsonElement[]>();
        string? cursor = null;
        do
        {
            if (pages.Count > 0 && betweenPages is not null)
            {
                await betweenPages();
            }

            using var response = await system.GetAsync(
                reader,
                $"/v1/conversations/{conversation}/members?limit={limit}" + (cursor is null ? "" : $"&cursor={cursor}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            pages.Add([.. page.GetProperty("items").EnumerateArray()]);
            cursor = page.GetProperty("next_cursor").GetString();
        }
        while (cursor is not null && pages.Count < 50);

        return pages;
    }

    public static (Guid Id, string Role) IdAndRole(JsonElement member) =>
        (member.GetProperty("user").GetProperty("id").GetGuid(), member.GetProperty("role").GetString()!);

    public static async Task<HttpResponseMessage> CallAsync(
        this TestSystem system,
        HttpMethod method,
        string path,
        User? caller,
        object? body = null,
        string? key = null,
        RoleHost? api = null,
        HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (caller is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        }

        if (key is not null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        return await (client ?? (api ?? system.Api).Client).SendAsync(request, Token);
    }

    public static async Task SentAsync(this TestSystem system, User sender, Guid conversation, string text)
    {
        using var response = await system.SendAsync(sender, conversation, text);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public static async Task<JsonElement[]> HistoryAsync(this TestSystem system, User reader, Guid conversation)
    {
        var messages = new List<JsonElement>();
        while (true)
        {
            var last = messages.Count == 0 ? 0 : messages[^1].GetProperty("seq").GetInt64();
            using var response = await system.GetAsync(
                reader, $"/v1/conversations/{conversation}/messages?after_seq={last}&limit=100");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            messages.AddRange(page.GetProperty("items").EnumerateArray());
            if (!page.GetProperty("has_more_after").GetBoolean())
            {
                return [.. messages];
            }
        }
    }

    public static async Task<IReadOnlyList<long>> ReadableSeqsAsync(this TestSystem system, User reader, Guid conversation) =>
        [.. (await system.HistoryAsync(reader, conversation)).Select(message => message.GetProperty("seq").GetInt64())];

    public static async Task<JsonElement> InboxItemAsync(this TestSystem system, User reader, Guid conversation)
    {
        using var response = await system.GetAsync(reader, "/v1/sync/inbox");
        var page = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        return Assert.Single(
            page.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == conversation);
    }

    /// <summary>As STORY-0206 will do it.</summary>
    public static Task RenameAsync(this TestSystem system, Guid group, string title, Guid? picture) =>
        system.ExecuteAsync($"""
            UPDATE messaging.conversations
               SET title = '{title}', avatar_attachment_id = {(picture is null ? "NULL" : $"'{picture}'")} WHERE id = '{group}'
            """);

    public static (string? Name, Guid? Picture) NameAndPicture(JsonElement conversation) => (
        conversation.GetProperty("title").GetString(),
        conversation.GetProperty("avatar_attachment_id").Deserialize<Guid?>());

    /// <summary>The code of a problem.</summary>
    public static async Task<string> CodeAsync(this HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString()!;

    /// <summary>
    /// Receives until the messages up to <paramref name="lastSeq"/> and, if named, the change have arrived. Returns the
    /// data of the frames from <paramref name="firstSeq"/> on. Delivery runs in the background, so a new connection may
    /// still get what happened just before it; the same message twice, or <paramref name="neverSeq"/>, is an error.
    /// </summary>
    public static async Task<(JsonElement[] Messages, JsonElement? Change)> ReceiveAsync(
        this RealtimeClient client, long firstSeq, long lastSeq, string? change = null, long? neverSeq = null)
    {
        var messages = new SortedDictionary<long, JsonElement>();
        JsonElement? changed = null;
        while (Enumerable.Range((int)firstSeq, (int)(lastSeq - firstSeq + 1)).Any(seq => !messages.ContainsKey(seq))
            || (change is not null && changed is null))
        {
            var frame = await client.ReceiveAsync();
            var data = frame.GetProperty("data");
            if (frame.GetProperty("type").GetString() == "message.new")
            {
                var message = data.GetProperty("message");
                Assert.NotEqual(neverSeq, message.GetProperty("seq").GetInt64());
                messages.Add(message.GetProperty("seq").GetInt64(), message);
            }
            else
            {
                Assert.Equal("membership.changed", frame.GetProperty("type").GetString());
                if (data.GetProperty("change").GetString() == change)
                {
                    Assert.Null(changed);
                    changed = data;
                }
            }
        }

        return ([.. messages.Where(message => message.Key >= firstSeq).Select(message => message.Value)], changed);
    }

    public static Guid[] Ids(JsonElement list) => [.. list.EnumerateArray().Select(id => id.GetGuid())];

    public static Task<T?> QueryAsync<T>(this TestSystem system, string sql) =>
        PostgreSqlFixture.QueryAsync<T>(system.AdminConnectionString, sql, Token);

    /// <summary>
    /// Until this many transactions wait for a lock. Requests that queue behind another waiting one are blocked by that
    /// one, so all of them are counted.
    /// </summary>
    public static async Task WaitForTransactionsAsync(this TestSystem system, int count)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (await system.CountAsync(
                "pg_stat_activity WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0") >= count)
            {
                return;
            }

            await Task.Delay(10, Token);
        }

        Assert.Fail("The requests do not wait.");
    }

    public static async Task<long> CountAsync(this TestSystem system, string condition) =>
        await system.QueryAsync<long>($"SELECT count(*) FROM {condition}");

    /// <summary>
    /// Everything that has to be true of a group at any moment: seq has no gaps (INV-10), one owner, or archived without
    /// members (INV-16), one version and one system message per change (INV-17, INV-22), and every window begins and ends
    /// at the message that says so.
    /// </summary>
    public static async Task AssertConsistentAsync(this TestSystem system, Guid group) => Assert.Equal(
        "t t t t t t",
        await system.QueryAsync<string>($"""
            WITH c AS (SELECT * FROM messaging.conversations WHERE id = '{group}'),
                 m AS (SELECT * FROM messaging.conversation_members WHERE conversation_id = '{group}'),
                 s AS (SELECT * FROM messaging.messages WHERE conversation_id = '{group}')
            SELECT concat_ws(' ',
              (SELECT c.last_seq = (SELECT count(*) FROM s) AND c.last_seq = (SELECT max(seq) FROM s) FROM c),
              (SELECT c.member_count = (SELECT count(*) FROM m WHERE left_at_seq IS NULL) FROM c),
              (SELECT CASE WHEN c.status = 'archived' THEN c.member_count = 0
                           ELSE (SELECT count(*) = 1 FROM m WHERE left_at_seq IS NULL AND role = 'owner') END FROM c),
              (SELECT c.membership_version = (SELECT count(*) FROM s WHERE type LIKE 'system.%') FROM c),
              (SELECT coalesce(bool_and(EXISTS (
                        SELECT FROM s WHERE s.seq = m.joined_at_seq + 1
                           AND (s.type = 'system.group_created'
                                OR s.type = 'system.member_added' AND s.content -> 0 -> 'target_ids' ? m.user_id::text))), true) FROM m),
              (SELECT coalesce(bool_and(EXISTS (
                        SELECT FROM s WHERE s.seq = m.left_at_seq
                           AND (s.type = 'system.member_left' AND s.sender_id = m.user_id
                                OR s.type = 'system.member_removed' AND s.content -> 0 -> 'target_ids' ? m.user_id::text))), true)
                 FROM m WHERE left_at_seq IS NOT NULL))
            """));
}

/// <summary>Holds the lock of a conversation, so that a test decides what a waiting request finds afterwards.</summary>
internal sealed class HeldConversation : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly string _adminConnectionString;

    private HeldConversation(string adminConnectionString)
    {
        _adminConnectionString = adminConnectionString;
        _connection = new NpgsqlConnection(adminConnectionString);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static async Task<HeldConversation> LockAsync(TestSystem system, Guid conversation)
    {
        var held = new HeldConversation(system.AdminConnectionString);
        await held._connection.OpenAsync(Token);
        await held.ExecuteAsync($"BEGIN; SELECT FROM messaging.conversations WHERE id = '{conversation}' FOR UPDATE");
        return held;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _connection);
        await command.ExecuteNonQueryAsync(Token);
    }

    /// <summary>Until this many other transactions wait for the lock.</summary>
    public async Task WaitForWaitingAsync(int count = 1)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            var waiting = await PostgreSqlFixture.QueryAsync<long>(
                _adminConnectionString,
                $"SELECT count(*) FROM pg_stat_activity WHERE {_connection.ProcessID} = ANY(pg_blocking_pids(pid))",
                Token);
            if (waiting >= count)
            {
                return;
            }

            await Task.Delay(10, Token);
        }

        Assert.Fail("Nobody waits for the lock.");
    }

    public Task ReleaseAsync() => ExecuteAsync("COMMIT");

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
