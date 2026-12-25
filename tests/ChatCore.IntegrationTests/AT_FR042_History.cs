using System.Net;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>FR-042: history by seq, only within the read window (BR-008, INV-13).</summary>
public sealed class AT_FR042_History(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_many_messages_scrolling_up_and_catching_up_visit_each_once()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        await FillAsync(conversation, alice, 120);

        var backwards = new List<long>();
        var before = 121L;
        JsonElement page;
        do
        {
            page = await ReadAsync(alice, conversation, $"before_seq={before}");
            Assert.True(page.GetProperty("items").GetArrayLength() <= 50); // The default page (FR-042).
            backwards.InsertRange(0, Seqs(page));
            before = backwards[0];
        }
        while (page.GetProperty("has_more_before").GetBoolean());

        var forwards = new List<long>();
        do
        {
            page = await ReadAsync(alice, conversation, $"after_seq={(forwards.Count == 0 ? 0 : forwards[^1])}&limit=37");
            forwards.AddRange(Seqs(page));
        }
        while (page.GetProperty("has_more_after").GetBoolean());

        var all = Enumerable.Range(1, 120).Select(seq => (long)seq);
        Assert.Equal(all, backwards);
        Assert.Equal(all, forwards);
    }

    [Fact]
    public async Task Given_a_message_from_a_notification_loads_both_sides_of_it()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        await FillAsync(conversation, alice, 100);

        var page = await ReadAsync(alice, conversation, "around_seq=50&limit=10");

        Assert.Equal(Enumerable.Range(45, 10).Select(seq => (long)seq), Seqs(page));
        Assert.True(page.GetProperty("has_more_before").GetBoolean());
        Assert.True(page.GetProperty("has_more_after").GetBoolean());
    }

    [Fact]
    public async Task Given_messages_arrive_while_paging_no_page_shifts()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        await FillAsync(conversation, alice, 30);

        var first = await ReadAsync(alice, conversation, "before_seq=31&limit=10");
        for (var message = 0; message < 5; message++)
        {
            (await cluster.SendAsync(alice, conversation, "new")).Dispose();
        }

        var second = await ReadAsync(alice, conversation, $"before_seq={Seqs(first)[0]}&limit=10");

        Assert.Equal(Enumerable.Range(11, 20).Select(seq => (long)seq), [.. Seqs(second), .. Seqs(first)]);
        Assert.Equal(35, second.GetProperty("head").GetProperty("last_seq").GetInt64());
    }

    [Theory]
    [InlineData("after_seq=0&limit=100")]
    [InlineData("before_seq=1000&limit=100")]
    [InlineData("around_seq=1&limit=100")]
    [InlineData("around_seq=30&limit=100")]
    public async Task INV13_a_former_member_reads_exactly_the_window(string query)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await FillAsync(conversation, alice, 30);
        await cluster.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET joined_at_seq = 10, left_at_seq = 20
             WHERE conversation_id = '{conversation}' AND user_id = '{bob.Id}'
            """);

        var page = await ReadAsync(bob, conversation, query);

        Assert.Equal(Enumerable.Range(11, 10).Select(seq => (long)seq), Seqs(page));
        Assert.False(page.GetProperty("has_more_before").GetBoolean());
        Assert.False(page.GetProperty("has_more_after").GetBoolean());
        // How active the conversation is after the removal is not shown either.
        Assert.False(page.TryGetProperty("head", out _));
        Assert.DoesNotContain("text 21", page.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("outsider")]
    [InlineData("other workspace")]
    [InlineData("archived")] // BR-007
    [InlineData("unknown")]
    public async Task Given_no_right_to_see_the_conversation_returns_404(string who)
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(who is "outsider" ? [alice.Id] : [alice.Id, bob.Id]);
        if (who is "other workspace" or "archived")
        {
            var change = who is "archived" ? "status = 'archived'" : "workspace_id = gen_random_uuid()";
            await cluster.ExecuteAsync($"UPDATE messaging.conversations SET {change} WHERE id = '{conversation}'");
        }

        using var response = await cluster.GetAsync(
            bob, $"/v1/conversations/{(who == "unknown" ? Cluster.NewId() : conversation)}/messages?after_seq=0");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Given_no_token_returns_401()
    {
        using var response = await cluster.GetAsync(null, $"/v1/conversations/{Cluster.NewId()}/messages?after_seq=0");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Message_looks_the_same_as_when_it_was_sent_and_hides_the_client_msg_id_from_others()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        using var sent = await cluster.SendAsync(alice, conversation, "Xin chào 👋");

        var own = await ReadAsync(alice, conversation, "after_seq=0");
        var others = await ReadAsync(bob, conversation, "after_seq=0");

        Assert.Equal(
            (await FLOW_F02_SendAcrossGateways.ReadAsync(sent)).GetRawText(), own.GetProperty("items")[0].GetRawText());
        Assert.Equal(JsonValueKind.Null, others.GetProperty("items")[0].GetProperty("client_msg_id").ValueKind);
    }

    [Fact]
    public async Task Recalled_message_keeps_its_place_without_content()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        await FillAsync(conversation, alice, 3);
        await cluster.ExecuteAsync($"""
            UPDATE messaging.messages SET content = NULL, fallback = NULL, deleted_at = now(), deleted_by = sender_id
             WHERE conversation_id = '{conversation}' AND seq = 2
            """);

        var page = await ReadAsync(alice, conversation, "after_seq=0");

        Assert.Equal([1, 2, 3], Seqs(page));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("items")[1].GetProperty("content").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, page.GetProperty("items")[1].GetProperty("deleted_at").ValueKind);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("after_seq=1&before_seq=5", "")]
    [InlineData("after_seq=-1", "/after_seq")]
    [InlineData("before_seq=9007199254740992", "/before_seq")]
    [InlineData("after_seq=1&limit=0", "/limit")]
    [InlineData("after_seq=1&limit=101", "/limit")]
    [InlineData("after_seq=x", null)]
    [InlineData("after_seq=99999999999999999999", null)]
    public async Task Given_invalid_parameters_returns_400(string query, string? field)
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        using var response = await cluster.GetAsync(alice, $"/v1/conversations/{conversation}/messages?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (!string.IsNullOrEmpty(field))
        {
            var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
        }
    }

    [Fact]
    public async Task Answers_with_user_data_are_not_cached()
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);

        using var response = await cluster.GetAsync(alice, $"/v1/conversations/{conversation}/messages?after_seq=0");

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    internal static long[] Seqs(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("seq").GetInt64())];

    private async Task<JsonElement> ReadAsync(User reader, Guid conversation, string query)
    {
        using var response = await cluster.GetAsync(reader, $"/v1/conversations/{conversation}/messages?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private Task FillAsync(Guid conversation, User sender, int count) => cluster.ExecuteAsync($$"""
        INSERT INTO messaging.messages
          (conversation_id, seq, id, workspace_id, sender_id, client_msg_id, type, content, fallback)
        SELECT '{{conversation}}', seq, uuidv7(), '{{Cluster.WorkspaceId}}', '{{sender.Id}}', uuidv7(), 'text',
               jsonb_build_array(jsonb_build_object('type', 'text', 'text', 'text ' || seq)), 'text ' || seq
          FROM generate_series(1, {{count}}) AS seq;
        UPDATE messaging.conversations SET last_seq = {{count}} WHERE id = '{{conversation}}'
        """);
}
