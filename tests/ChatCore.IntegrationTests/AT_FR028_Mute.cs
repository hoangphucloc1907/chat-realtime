using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatCore.IntegrationTests;

/// <summary>FR-028: a member mutes a conversation for themselves. Messages arrive and count as before, and nobody else learns of it.</summary>
public sealed class AT_FR028_Mute(Cluster cluster) : IClassFixture<Cluster>
{
    [Theory]
    [InlineData(3_600)]
    [InlineData(8 * 3_600)]
    [InlineData(7 * 24 * 3_600)]
    public async Task For_some_time_counts_from_now_by_the_clock_of_the_server(int seconds)
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);
        var before = TimeProvider.System.GetUtcNow();

        var until = Until(await MuteAsync(me, group, new { muted_for_seconds = seconds }));

        // Containers and this machine have one clock here; a few seconds for the request.
        Assert.InRange(
            DateTimeOffset.Parse(until!, System.Globalization.CultureInfo.InvariantCulture),
            before.AddSeconds(seconds - 5),
            before.AddSeconds(seconds + 30));
        Assert.Equal(until, Until(await EntryAsync(me, group)));
    }

    [Fact]
    public async Task Until_turned_on_again_and_back_also_in_a_1_1()
    {
        var (me, other) = (User.Create(), User.Create());
        var direct = await OpenDirectAsync(me, other);

        Assert.Equal("infinity", Until(await MuteAsync(me, direct, new { muted_until = "infinity" })));
        Assert.Equal("infinity", Until(await EntryAsync(me, direct)));
        Assert.Null(Until(await EntryAsync(other, direct)));

        var on = await MuteAsync(me, direct, new { muted_until = (string?)null });
        Assert.Null(Until(on));
        Assert.Equal(other.Id, on.GetProperty("peer").GetProperty("id").GetGuid());
        Assert.Null(Until(await EntryAsync(me, direct)));
    }

    [Fact]
    public async Task Messages_still_come_count_and_order_the_list()
    {
        var (me, other) = (User.Create(), User.Create());
        var muted = await QuietGroupAsync(other, me);
        var loud = await QuietGroupAsync(other, me);
        await MuteAsync(me, muted, new { muted_until = "infinity" });
        await using var socket = await RealtimeClient.ConnectAsync(cluster.Gateway1, me);

        using var sent = await cluster.SendAsync(other, muted, "Chào");

        Assert.Equal("message.new", (await socket.ReceiveAsync()).GetProperty("type").GetString());
        var items = await InboxAsync(me);
        Assert.Equal([muted, loud], items.Select(item => item.GetProperty("id").GetGuid()));
        Assert.Equal(1, items[0].GetProperty("me").GetProperty("unread_count").GetInt64());
    }

    [Fact]
    public async Task All_my_devices_are_told_and_nobody_else_learns_of_it()
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await QuietGroupAsync(other, me);
        await using var mine = await RealtimeClient.ConnectAsync(cluster.Gateway1, me);
        await using var myOther = await RealtimeClient.ConnectAsync(cluster.Gateway2, me.OnAnotherDevice());
        await using var theirs = await RealtimeClient.ConnectAsync(cluster.Gateway1, other);

        var answer = await MuteAsync(me, group, new { muted_for_seconds = 3600 });

        foreach (var device in (RealtimeClient[])[mine, myOther])
        {
            var frame = await device.ReceiveAsync();
            Assert.Equal("conversation.updated", frame.GetProperty("type").GetString());
            Assert.Equal(answer.GetRawText(), frame.GetProperty("data").GetProperty("conversation").GetRawText());
        }

        Assert.Empty(await theirs.DrainAsync());
        foreach (var path in (string[])[$"/v1/conversations/{group}/members", "/v1/sync/inbox"])
        {
            using var response = await cluster.GetAsync(other, path);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain("\"settings_version\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\"muted_until\":\"", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Every_change_has_a_higher_version_also_when_they_come_at_once()
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);

        await Task.WhenAll(Enumerable.Range(1, 10).Select(hours =>
            MuteAsync(me.OnAnotherDevice(), group, new { muted_for_seconds = hours * 3600 })));

        Assert.Equal(10, (await EntryAsync(me, group)).GetProperty("me").GetProperty("settings_version").GetInt64());
        // Nothing to change is no change.
        Assert.Equal(10, (await MuteAsync(me, group, new { })).GetProperty("me").GetProperty("settings_version").GetInt64());
    }

    [Fact]
    public async Task Whoever_has_left_has_nothing_to_mute_and_finds_the_setting_again_after_coming_back()
    {
        var (owner, me) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(owner, me);
        await MuteAsync(me, group, new { muted_until = "infinity" });
        await cluster.RemovedAsync(owner, group, me);

        using var refused = await PatchAsync(me, group, new { muted_until = (string?)null });
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);

        await cluster.AddedAsync(owner, group, me);
        Assert.Equal("infinity", Until(await EntryAsync(me, group))); // OQ-029: own settings stay.
    }

    [Theory]
    [InlineData("""{"muted_until":"tomorrow"}""", "/muted_until")]
    [InlineData("""{"muted_until":1}""", "/muted_until")]
    [InlineData("""{"muted_until":"2027-06-01T10:00:00"}""", "/muted_until")]
    [InlineData("""{"muted_until":"2027-06-01"}""", "/muted_until")]
    [InlineData("""{"muted_until":"0001-01-01T00:00:00Z"}""", "/muted_until")]
    [InlineData("""{"muted_for_seconds":59}""", "/muted_for_seconds")]
    [InlineData("""{"muted_for_seconds":99999999999}""", "/muted_for_seconds")]
    [InlineData("""{"muted_for_seconds":"3600"}""", "/muted_for_seconds")]
    [InlineData("""{"muted_for_seconds":null}""", "/muted_for_seconds")]
    [InlineData("""{"muted_for_seconds":3600,"muted_until":"infinity"}""", "/muted_for_seconds")]
    public async Task What_is_no_time_is_refused_by_name_and_changes_nothing(string body, string field)
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);

        using var response = await PatchAsync(me, group, JsonSerializer.Deserialize<JsonElement>(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            field,
            (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0].GetProperty("pointer").GetString());
        Assert.Null(Until(await EntryAsync(me, group)));
    }

    [Fact]
    public async Task A_moment_in_utc_is_stored_as_it_is()
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);

        Assert.Equal("2099-06-01T10:00:00Z", Until(await MuteAsync(me, group, new { muted_until = "2099-06-01T10:00:00Z" })));
    }

    [Theory]
    [InlineData("status = 'archived'")]
    [InlineData("workspace_id = gen_random_uuid()")]
    public async Task One_that_is_closed_or_of_another_workspace_cannot_be_muted(string change)
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);
        await cluster.ExecuteAsync($"UPDATE messaging.conversations SET {change} WHERE id = '{group}'");

        using var refused = await PatchAsync(me, group, new { muted_until = "infinity" });

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(0, await PostgreSqlFixture.QueryAsync<long>(
            cluster.AdminConnectionString,
            $"SELECT count(*) FROM messaging.conversation_members WHERE conversation_id = '{group}' AND settings_version > 0",
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Too_many_changes_are_refused_for_this_person_alone()
    {
        var api = cluster.Start("api", ("RateLimits:ConversationSettingsPerUser:Permits", "2"));
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);
        var body = new { muted_until = "infinity" };
        for (var change = 0; change < 2; change++)
        {
            using var accepted = await cluster.CallAsync(HttpMethod.Patch, $"/v1/conversations/{group}/me", me, body, api: api);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        using var refused = await cluster.CallAsync(HttpMethod.Patch, $"/v1/conversations/{group}/me", me, body, api: api);
        using var somebodyElse = await cluster.CallAsync(HttpMethod.Patch, $"/v1/conversations/{group}/me", other, body, api: api);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, somebodyElse.StatusCode);
    }

    [Theory]
    [InlineData("""{"pinned":true}""")]
    [InlineData("""{"archived":false,"muted_until":"infinity"}""")]
    public async Task Pinning_and_archiving_say_that_they_are_not_there_yet_and_nothing_is_changed(string body)
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);

        using var response = await PatchAsync(me, group, JsonSerializer.Deserialize<JsonElement>(body));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            "conversation.setting_not_available",
            (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString());
        Assert.Null(Until(await EntryAsync(me, group)));
    }

    [Fact]
    public async Task What_is_stored_is_a_success_also_when_my_devices_cannot_be_told()
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(other, me);
        var api = cluster.Start("api", services =>
            services.Replace(ServiceDescriptor.Singleton<IRealtimeFanout>(new Repairs.LostFanout())));

        using var response = await cluster.CallAsync(
            HttpMethod.Patch, $"/v1/conversations/{group}/me", me, new { muted_until = "infinity" }, api: api);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("infinity", Until(await FLOW_F02_SendAcrossGateways.ReadAsync(response)));
        Assert.Equal("infinity", Until(await EntryAsync(me, group)));
    }

    /// <summary>CG-31: the page is closed right after the click.</summary>
    [Fact]
    public async Task My_other_devices_are_told_also_when_the_one_that_asked_is_gone()
    {
        var (me, other) = (User.Create(), User.Create());
        var group = await QuietGroupAsync(other, me);
        await using var myOther = await RealtimeClient.ConnectAsync(cluster.Gateway1, me.OnAnotherDevice());
        using var gone = new CancellationTokenSource();
        var api = cluster.Start("api", services => services.Replace(ServiceDescriptor.Singleton<IInboxStore>(provider =>
            new InterruptedInbox(ActivatorUtilities.CreateInstance<PostgreSqlInboxStore>(provider), gone))));
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/v1/conversations/{group}/me")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { muted_until = "infinity" }),
            Headers = { Authorization = new("Bearer", me.Token) },
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.Client.SendAsync(request, gone.Token));

        var frame = await myOther.ReceiveAsync();
        Assert.Equal("conversation.updated", frame.GetProperty("type").GetString());
        Assert.Equal("infinity", Until(frame.GetProperty("data").GetProperty("conversation")));
    }

    [Fact]
    public async Task Switched_off_it_does_not_exist()
    {
        var api = cluster.Start("api", ("Features:conversations.mute", "false"));
        var me = User.Create();
        var group = await cluster.CreateGroupAsync(me);

        using var response = await cluster.CallAsync(
            HttpMethod.Patch, $"/v1/conversations/{group}/me", me, new { muted_for_seconds = 3600 }, api: api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Made without an event: the news of a new group could arrive after a device has connected, before what a test waits for.</summary>
    private Task<Guid> QuietGroupAsync(User owner, User member) => cluster.CreateConversationAsync(owner.Id, member.Id);

    private Task<HttpResponseMessage> PatchAsync(User member, Guid conversation, object body) =>
        cluster.CallAsync(HttpMethod.Patch, $"/v1/conversations/{conversation}/me", member, body);

    private async Task<JsonElement> MuteAsync(User member, Guid conversation, object body)
    {
        using var response = await PatchAsync(member, conversation, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private async Task<JsonElement[]> InboxAsync(User reader)
    {
        using var response = await cluster.GetAsync(reader, "/v1/sync/inbox");
        return [.. (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items").EnumerateArray()];
    }

    private async Task<JsonElement> EntryAsync(User reader, Guid conversation) =>
        Assert.Single(await InboxAsync(reader), item => item.GetProperty("id").GetGuid() == conversation);

    private async Task<Guid> OpenDirectAsync(User me, User other)
    {
        using var response = await cluster.CallAsync(
            HttpMethod.Post, "/v1/conversations/direct", me, new { user_id = other.Id });
        return (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("id").GetGuid();
    }

    private static string? Until(JsonElement conversation) =>
        conversation.GetProperty("me").GetProperty("muted_until").GetString();

    /// <summary>The client goes away as soon as the change is stored.</summary>
    private sealed class InterruptedInbox(IInboxStore inner, CancellationTokenSource client) : IInboxStore
    {
        public Task<IReadOnlyList<InboxEntry>> ReadAsync(
            Guid workspaceId,
            Guid userId,
            InboxFilter filter,
            InboxPosition? after,
            int limit,
            CancellationToken cancellationToken) =>
            inner.ReadAsync(workspaceId, userId, filter, after, limit, cancellationToken);

        public async Task<IReadOnlyDictionary<Guid, InboxEntry>> FindAsync(
            Guid conversationId, IReadOnlyList<Guid> userIds, CancellationToken cancellationToken)
        {
            await client.CancelAsync();
            await Task.Delay(200, CancellationToken.None); // Until the server has noticed it.
            return await inner.FindAsync(conversationId, userIds, cancellationToken);
        }
    }
}
