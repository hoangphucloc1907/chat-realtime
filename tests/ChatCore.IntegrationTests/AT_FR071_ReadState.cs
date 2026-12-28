using System.Diagnostics;
using System.Net;
using ChatCore.Platform.Realtime;
using static ChatCore.IntegrationTests.Receipts;

namespace ChatCore.IntegrationTests;

/// <summary>FR-071, flow F06: what one device has read, the other devices of the same person know (ADR-0010).</summary>
public sealed class AT_FR071_ReadState(RepairSystem servers) : IClassFixture<RepairSystem>
{
    /// <summary>FR-071 and QS-019.</summary>
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(2);

    private TestSystem System => servers.System;

    [Fact]
    public async Task Reading_on_one_device_updates_the_unread_count_of_the_other()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 5);
        await using var laptop = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway2, bob.OnAnotherDevice());
        Assert.Equal(5, (await MeAsync(bob, conversation)).Unread);
        var watch = Stopwatch.StartNew();

        await laptop.ReadAsync(conversation, 3);

        var frame = await phone.ReceiveAsync();
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, _limit);
        Assert.Equal(Marker(conversation, "3/3"), Describe(frame));
        // The same as after loading again (test-strategy §2, state convergence).
        Assert.Equal((3, 3, 2), await MeAsync(bob, conversation));
        Assert.Empty(await laptop.DrainAsync()); // It knows what it has reported.
        Assert.Equal("0/0", await System.PointersAsync(conversation, alice));
    }

    [Fact]
    public async Task Read_state_never_decreases()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 9);
        await using var laptop = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway2, bob.OnAnotherDevice());
        await laptop.ReadAsync(conversation, 5);
        Assert.Equal(Marker(conversation, "5/5"), await phone.NextAsync());

        // Older, the same, and received less than was read.
        await laptop.ReadAsync(conversation, 2);
        await laptop.ReadAsync(conversation, 5);
        await laptop.DeliveredAsync(4, conversation);
        await System.AppliedAsync();

        Assert.Equal("5/5", await System.PointersAsync(conversation, bob));
        Assert.Empty(await phone.DrainAsync());

        // Received further than read: only this pointer moves.
        await laptop.DeliveredAsync(8, conversation);
        Assert.Equal(Marker(conversation, "8/5"), await phone.NextAsync());
        await laptop.ReadAsync(conversation, 6);
        Assert.Equal(Marker(conversation, "8/6"), await phone.NextAsync());
        Assert.Empty(await laptop.DrainAsync());
    }

    [Fact]
    public async Task Pointer_beyond_the_last_message_stops_there_and_the_device_is_told()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 3);
        await using var laptop = await RealtimeClient.ConnectAsync(System.Gateway1, bob);

        await laptop.ReadAsync(conversation, ReceiptCommands.MaxSeq);

        Assert.Equal(Marker(conversation, "3/3"), await laptop.NextAsync());
        // The next message is unread again.
        using var sent = await System.SendAsync(alice, conversation, "x");
        Assert.Equal((3, 3, 1), await MeAsync(bob, conversation));
    }

    [Fact]
    public async Task One_frame_reports_several_conversations()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversations = new List<Guid>();
        for (var number = 0; number < 50; number++)
        {
            conversations.Add(await System.CreateConversationAsync(alice.Id, bob.Id));
            await System.FillAsync(conversations[^1], alice, 2);
        }

        await using var laptop = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway1, bob.OnAnotherDevice());

        await laptop.DeliveredAsync(2, [.. conversations]);

        var told = new List<string>();
        while (told.Count < conversations.Count)
        {
            told.Add(await phone.NextAsync());
        }

        Assert.Equal(conversations.Select(id => Marker(id, "2/0")).Order(), told.Order());
    }

    [Fact]
    public async Task Without_a_WebSocket_the_request_does_the_same()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 5);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway1, bob.OnAnotherDevice());

        using var delivered = await System.ReportAsync(bob, conversation, new { delivered_seq = 5 });
        Assert.Equal(HttpStatusCode.Accepted, delivered.StatusCode);
        Assert.Equal(Marker(conversation, "5/0"), await phone.NextAsync());

        using var both = await System.ReportAsync(bob, conversation, new { delivered_seq = 1, read_seq = 4 });
        Assert.Equal(HttpStatusCode.Accepted, both.StatusCode);
        Assert.Equal(Marker(conversation, "5/4"), await phone.NextAsync());
    }

    [Theory]
    [InlineData("{}", "/read_seq")]
    [InlineData("""{"read_seq":-1}""", "/read_seq")]
    [InlineData("""{"delivered_seq":9007199254740992}""", "/delivered_seq")]
    public async Task Request_that_is_wrong_is_refused(string body, string field)
    {
        var bob = User.Create();
        var conversation = await System.CreateConversationAsync(bob.Id);

        using var response = await System.ReportAsync(
            bob, conversation, global::System.Text.Json.JsonSerializer.Deserialize<object>(body)!);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    [Fact]
    public async Task Report_of_an_outsider_changes_nothing_and_looks_like_one_about_nothing()
    {
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 3);
        await using var ofAlice = await RealtimeClient.ConnectAsync(System.Gateway1, alice, Capability);
        await using var ofOutsider = await RealtimeClient.ConnectAsync(System.Gateway1, outsider, Capability);
        await using var other = await RealtimeClient.ConnectAsync(System.Gateway1, outsider.OnAnotherDevice(), Capability);

        await ofOutsider.ReadAsync(conversation, 3);
        await ofOutsider.DeliveredAsync(3, conversation, Cluster.NewId());
        using var refused = await System.ReportAsync(outsider, conversation, new { read_seq = 3 });
        using var nothing = await System.ReportAsync(outsider, Cluster.NewId(), new { read_seq = 3 });
        await System.AppliedAsync();

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, nothing.StatusCode);
        Assert.Equal(await refused.CodeAsync(), await nothing.CodeAsync());
        Assert.Equal(["0/0", "0/0"], [await System.PointersAsync(conversation, alice), await System.PointersAsync(conversation, bob)]);
        foreach (var client in (RealtimeClient[])[ofAlice, ofOutsider, other])
        {
            Assert.Empty(await client.DrainAsync());
        }
    }

    [Fact]
    public async Task Former_member_reads_up_to_the_removal_and_the_group_is_not_told()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob); // 1
        await System.SentAsync(alice, group, "Before"); // 2
        await System.RemovedAsync(alice, group, bob); // 3
        await System.SentAsync(alice, group, "After"); // 4
        await using var ofAlice = await RealtimeClient.ConnectAsync(System.Gateway1, alice, Capability);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway2, bob.OnAnotherDevice(), Capability);
        // What was sent before may still be on its way.
        await System.AppliedAsync();
        await ofAlice.DrainAsync();
        await phone.DrainAsync();

        using var response = await System.ReportAsync(bob, group, new { read_seq = 4 });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(Marker(group, "3/3"), await phone.NextAsync());
        Assert.Equal((3, 3, 0), await MeAsync(bob, group));
        await System.AppliedAsync();
        Assert.Empty(await ofAlice.DrainAsync());
    }

    [Fact]
    public async Task Archived_group_answers_like_one_that_does_not_exist()
    {
        var alice = User.Create();
        var group = await System.CreateGroupAsync(alice);
        await System.RemovedAsync(alice, group, alice);

        using var response = await System.ReportAsync(alice, group, new { read_seq = 2 });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Frame_about_an_archived_group_changes_nothing()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob); // 1
        await System.RemovedAsync(alice, group, bob); // 2
        await System.RemovedAsync(alice, group, alice); // 3, nobody is left
        var before = await System.PointersAsync(group, bob);
        await using var laptop = await RealtimeClient.ConnectAsync(System.Gateway1, bob);

        await laptop.ReadAsync(group, 2); // The gateway does not check, so the worker has to.
        await laptop.DrainAsync(); // Its answer to a ping shows that the gateway has handled the report.
        await System.AppliedAsync();

        Assert.NotEqual("2/2", before);
        Assert.Equal(before, await System.PointersAsync(group, bob));
    }

    [Fact]
    public async Task Reporting_counts_like_a_sync()
    {
        await using var api = System.Start(
            "api", ("RateLimits:SyncPerUser:Permits", "1"), ("RateLimits:SyncPerUser:Seconds", "3600"));
        var bob = User.Create();
        var conversation = await System.CreateConversationAsync(bob.Id);

        using var first = await System.ReportAsync(bob, conversation, new { read_seq = 0 }, api);
        using var second = await System.ReportAsync(bob, conversation, new { read_seq = 0 }, api);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task While_the_feature_is_off_reports_are_ignored()
    {
        const string Off = "Features:messaging.receipts";
        var bob = User.Create();
        var conversation = await System.CreateConversationAsync(bob.Id);
        await System.FillAsync(conversation, bob, 3);
        await using var api = System.Start("api", (Off, "false"));
        await using var gateway = System.Start("gateway", (Off, "false"));
        await using var client = await RealtimeClient.OpenAsync(gateway, bob.Token);
        await client.SendAsync(
            "hello", new { client = new { name = "test", version = "1" }, capabilities = new[] { Capability } });
        var hello = (await client.ReceiveAsync()).GetProperty("data");

        await client.ReadAsync(conversation, 3);
        using var response = await System.ReportAsync(bob, conversation, new { read_seq = 3 }, api);

        Assert.Empty(hello.GetProperty("capabilities").EnumerateArray());
        Assert.Empty(await client.DrainAsync());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await System.AppliedAsync();
        Assert.Equal("0/0", await System.PointersAsync(conversation, bob));
    }

    [Theory]
    [InlineData("mark_read", """{"conversation_id":"@"}""")]
    [InlineData("mark_read", """{"conversation_id":"x","seq":1}""")]
    [InlineData("mark_read", """{"conversation_id":"@","seq":-1}""")]
    [InlineData("mark_read", """{"conversation_id":"@","seq":1.5}""")]
    [InlineData("mark_read", """{"conversation_id":"@","seq":"1"}""")]
    [InlineData("mark_read", """{"conversation_id":"@","seq":9007199254740992}""")]
    [InlineData("mark_read", "[]")]
    [InlineData("ack_delivered", """{"conversation_id":"@","seq":1}""")]
    [InlineData("ack_delivered", """{"items":[]}""")]
    [InlineData("ack_delivered", """{"items":[{"conversation_id":"@","seq":1},7]}""")]
    [InlineData("ack_delivered", """{"items":[{"conversation_id":"@","seq":1},{"conversation_id":"@"}]}""")]
    public async Task Frame_that_is_not_as_in_the_contract_gets_an_error_and_has_no_effect(string type, string data)
    {
        var bob = User.Create();
        var conversation = await System.CreateConversationAsync(bob.Id);
        await System.FillAsync(conversation, bob, 3);
        await using var client = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        var id = Cluster.NewId();

        await client.SendTextAsync(
            $$"""{"v":1,"type":"{{type}}","id":"{{id}}","data":{{data.Replace("@", $"{conversation}", StringComparison.Ordinal)}}}""");

        var error = await client.ReceiveAsync();
        Assert.Equal("invalid_frame", error.GetProperty("data").GetProperty("code").GetString());
        Assert.Equal(id, error.GetProperty("ref").GetGuid());
        await System.AppliedAsync();
        Assert.Equal("0/0", await System.PointersAsync(conversation, bob));
    }

    private async Task<(long Delivered, long Read, long Unread)> MeAsync(User reader, Guid conversation)
    {
        var me = (await System.InboxItemAsync(reader, conversation)).GetProperty("me");
        return (
            me.GetProperty("last_delivered_seq").GetInt64(),
            me.GetProperty("last_read_seq").GetInt64(),
            me.GetProperty("unread_count").GetInt64());
    }
}
