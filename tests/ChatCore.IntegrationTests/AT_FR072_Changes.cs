using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>
/// ADR-0009 §3: <c>GET …/changes</c> brings the current state of messages that were changed after a mod_seq. The changes
/// are made in the database until STORY-0310, 0311 and 0313 make them.
/// </summary>
public sealed class AT_FR072_Changes(Cluster cluster) : IClassFixture<Cluster>
{
    /// <summary>As an edit or a recall: under the lock of the conversation, with the next mod_seq (ADR-0007 §5).</summary>
    public static string Change(Guid conversation, long seq, long modSeq, string set = "edited_at = now()") => $"""
        UPDATE messaging.conversations SET last_mod_seq = {modSeq} WHERE id = '{conversation}';
        UPDATE messaging.messages SET mod_seq = {modSeq}, {set} WHERE conversation_id = '{conversation}' AND seq = {seq};
        """;

    [Fact]
    public async Task Brings_the_current_state_once_in_the_order_of_the_changes()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 4, bob);
        await cluster.ExecuteAsync(Change(group, seq: 4, modSeq: 1));
        await cluster.ExecuteAsync(Change(group, seq: 2, modSeq: 2));
        await cluster.ExecuteAsync(Change(group, seq: 3, modSeq: 3, "content = NULL, fallback = NULL, deleted_at = now()"));
        await cluster.ExecuteAsync(Change(group, seq: 4, modSeq: 4)); // Again, so its first change is no longer there.

        Assert.Equal([(2, 2), (3, 3), (4, 4)], await PlacesAsync(bob, group, after: 0));
        Assert.Equal([(4, 4)], await PlacesAsync(bob, group, after: 3));
        Assert.Empty(await PlacesAsync(bob, group, after: 4));

        var items = (await ReadAsync(bob, group, "?after_mod_seq=0")).GetProperty("items");
        Assert.NotEqual(JsonValueKind.Null, items[0].GetProperty("edited_at").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("content").ValueKind);
        // The same object as in the history (realtime-protocol §6).
        var history = await cluster.HistoryAsync(bob, group);
        Assert.Equal(history[1].GetRawText(), items[0].GetRawText());
    }

    [Fact]
    public async Task Pages_bring_every_change()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 5, bob);
        for (var number = 1; number <= 5; number++)
        {
            await cluster.ExecuteAsync(Change(group, seq: 7 - number, modSeq: number));
        }

        var (after, seqs) = (0L, new List<long>());
        for (var hasMore = true; hasMore;)
        {
            var page = await ReadAsync(bob, group, $"?after_mod_seq={after}&limit=2");
            hasMore = page.GetProperty("has_more").GetBoolean();
            seqs.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("seq").GetInt64()));
            after = page.GetProperty("items").EnumerateArray().Last().GetProperty("mod_seq").GetInt64();
        }

        Assert.Equal([6, 5, 4, 3, 2], seqs);
        Assert.False((await ReadAsync(bob, group, "?after_mod_seq=3&limit=2")).GetProperty("has_more").GetBoolean());
    }

    [Fact]
    public async Task BR008_only_messages_of_the_own_window_also_for_a_former_member()
    {
        var (alice, bob, dave) = (User.Create(), User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 1, bob); // 2
        await cluster.RemovedAsync(alice, group, bob); // 3
        await cluster.AddedAsync(alice, group, dave); // 4
        await SentAsync(alice, group); // 5
        await cluster.ExecuteAsync(Change(group, seq: 2, modSeq: 1));
        await cluster.ExecuteAsync(Change(group, seq: 5, modSeq: 2));

        Assert.Equal([(2, 1)], await PlacesAsync(bob, group, after: 0));
        Assert.Equal([(5, 2)], await PlacesAsync(dave, group, after: 0));
        Assert.Equal([(2, 1), (5, 2)], await PlacesAsync(alice, group, after: 0));
    }

    [Fact]
    public async Task Reading_on_misses_nothing_while_messages_are_sent_and_changed()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 1, bob);
        var api = cluster.Start("api", ("RateLimits:SyncPerUser:Permits", "1000000"));
        var changing = ChangeAsync();

        var (after, newest) = (0L, new Dictionary<long, long>());
        while (true)
        {
            var isLast = changing.IsCompleted;
            foreach (var (seq, modSeq) in await PlacesAsync(bob, group, after, api))
            {
                (newest[seq], after) = (modSeq, modSeq);
            }

            if (isLast)
            {
                break;
            }
        }

        await changing;
        Assert.Equal(80, newest[2]);
        for (var number = 0; number < 40; number++)
        {
            Assert.Equal((2 * number) + 1, newest.GetValueOrDefault(number + 3));
        }

        async Task ChangeAsync()
        {
            for (var number = 0; number < 40; number++)
            {
                await SentAsync(alice, group);
                var seq = number + 3;
                // The new message and at once an old one, so that a reader could see only the second change.
                await cluster.ExecuteAsync(
                    Change(group, seq, modSeq: (2 * number) + 1) + Change(group, seq: 2, modSeq: (2 * number) + 2));
            }
        }
    }

    [Fact]
    public async Task Message_that_is_sent_and_changed_while_the_changes_are_read_is_not_left_out()
    {
        // Between the check of the membership and the reading, a new message is sent and edited, and then an old one is
        // edited. A window from before would hide the first change and show the second one, whose mod_seq is larger: the
        // client would go on after it and never learn of the first.
        var (alice, bob) = (User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 1, bob);
        var api = cluster.Start("api", services =>
        {
            var original = services.Single(service => service.ServiceType == typeof(IMessageStore));
            services.AddSingleton<IMessageStore>(provider => new InterruptedStore(
                (IMessageStore)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!),
                async () =>
                {
                    await SentAsync(alice, group); // 3
                    await cluster.ExecuteAsync(Change(group, seq: 3, modSeq: 1) + Change(group, seq: 2, modSeq: 2));
                }));
        });

        Assert.Equal([(3, 1), (2, 2)], await PlacesAsync(bob, group, after: 0, api));
    }

    [Fact]
    public async Task BR025_counts_towards_the_limit_for_syncing()
    {
        var alice = User.Create();
        var group = await CreateAsync(alice, messages: 0, User.Create());
        var api = cluster.Start("api", ("RateLimits:SyncPerUser:Permits", "2"));

        foreach (var expected in (HttpStatusCode[])[HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests])
        {
            using var response = await cluster.GetAsync(alice, $"/v1/conversations/{group}/changes?after_mod_seq=0", api);
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task SEC021_only_the_author_sees_the_client_msg_id()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 1, bob);
        await cluster.ExecuteAsync(Change(group, seq: 2, modSeq: 1));

        Assert.Equal(JsonValueKind.String, await KindAsync(alice));
        Assert.Equal(JsonValueKind.Null, await KindAsync(bob));

        async Task<JsonValueKind> KindAsync(User reader) =>
            (await ReadAsync(reader, group, "?after_mod_seq=0")).GetProperty("items")[0].GetProperty("client_msg_id").ValueKind;
    }

    [Fact]
    public async Task Outsiders_get_the_answer_for_a_conversation_that_does_not_exist()
    {
        var (alice, outsider) = (User.Create(), User.Create());
        var group = await CreateAsync(alice, messages: 1, User.Create());

        foreach (var conversation in (Guid[])[group, Cluster.NewId()])
        {
            using var response = await cluster.GetAsync(outsider, $"/v1/conversations/{conversation}/changes?after_mod_seq=0");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var anonymous = await cluster.GetAsync(null, $"/v1/conversations/{group}/changes?after_mod_seq=0");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Theory]
    [InlineData("", "/after_mod_seq")]
    [InlineData("?after_mod_seq=-1", "/after_mod_seq")]
    [InlineData("?after_mod_seq=9007199254740992", "/after_mod_seq")]
    [InlineData("?after_mod_seq=0&limit=0", "/limit")]
    [InlineData("?after_mod_seq=0&limit=101", "/limit")]
    public async Task Wrong_question_names_the_field(string query, string field)
    {
        var alice = User.Create();
        var group = await CreateAsync(alice, messages: 0, User.Create());

        using var response = await cluster.GetAsync(alice, $"/v1/conversations/{group}/changes{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
    }

    private async Task<Guid> CreateAsync(User owner, int messages, params User[] members)
    {
        var group = await cluster.CreateGroupAsync(owner, members);
        for (var number = 0; number < messages; number++)
        {
            await SentAsync(owner, group);
        }

        return group;
    }

    private async Task SentAsync(User sender, Guid group)
    {
        using var response = await cluster.SendAsync(sender, group, "x");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<JsonElement> ReadAsync(User reader, Guid group, string query, RoleHost? api = null)
    {
        using var response = await cluster.GetAsync(reader, $"/v1/conversations/{group}/changes{query}", api);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private async Task<IEnumerable<(long Seq, long ModSeq)>> PlacesAsync(
        User reader, Guid group, long after, RoleHost? api = null) =>
        [.. (await ReadAsync(reader, group, $"?after_mod_seq={after}", api)).GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("seq").GetInt64(), item.GetProperty("mod_seq").GetInt64()))];

    /// <summary>Does something once after the first check of a membership.</summary>
    private sealed class InterruptedStore(IMessageStore store, Func<Task> interruption) : IMessageStore
    {
        private Func<Task>? _interruption = interruption;

        public async Task<Membership?> FindMembershipAsync(
            Guid conversationId, Guid workspaceId, Guid userId, CancellationToken cancellationToken)
        {
            var membership = await store.FindMembershipAsync(conversationId, workspaceId, userId, cancellationToken);
            if (Interlocked.Exchange(ref _interruption, null) is { } interrupt)
            {
                await interrupt();
            }

            return membership;
        }

        public Task<IReadOnlyList<Message>> ReadChangesAsync(
            Guid conversationId, Guid readerId, long afterModSeq, int limit, CancellationToken cancellationToken) =>
            store.ReadChangesAsync(conversationId, readerId, afterModSeq, limit, cancellationToken);

        public Task<StoredMessage?> AppendAsync(NewMessage message, CancellationToken cancellationToken) =>
            store.AppendAsync(message, cancellationToken);

        public Task<Message?> FindAsync(
            Guid conversationId, Guid workspaceId, Guid senderId, Guid clientMsgId, CancellationToken cancellationToken) =>
            store.FindAsync(conversationId, workspaceId, senderId, clientMsgId, cancellationToken);

        public Task<IReadOnlyList<Message>> ReadAsync(
            Guid conversationId, long firstSeq, long lastSeq, CancellationToken cancellationToken) =>
            store.ReadAsync(conversationId, firstSeq, lastSeq, cancellationToken);
    }
}
