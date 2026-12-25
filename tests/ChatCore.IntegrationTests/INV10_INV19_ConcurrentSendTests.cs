using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>
/// The two promises of the send transaction under concurrency: seq has no gaps and no duplicates (INV-10), and one
/// client_msg_id is one message (INV-19, R1 of chat-oss-research). Races do not show in one run, so every test repeats.
/// </summary>
public sealed class INV10_INV19_ConcurrentSendTests(Cluster cluster) : IClassFixture<Cluster>, IAsyncLifetime
{
    private const int Parallel = 50;
    private RoleHost _api = null!;

    public ValueTask InitializeAsync()
    {
        // Enough connections for 50 transactions that are really open at the same time.
        _api = cluster.Start("api", cluster.ConnectionStringWithPool(Parallel + 5));
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task INV10_seq_is_gapless_with_50_concurrent_transactions()
    {
        const int Rounds = 20;
        var senders = Enumerable.Range(0, 5).Select(_ => User.Create()).ToArray();
        var conversation = await cluster.CreateConversationAsync([.. senders.Select(sender => sender.Id)]);
        var expected = 0L;

        for (var round = 0; round < Rounds; round++)
        {
            var seqs = await SendTogetherAsync(Parallel, index =>
                SendAsync(senders[index % senders.Length], conversation, Cluster.NewId()));

            Assert.Equal(
                Enumerable.Range(1, Parallel).Select(offset => expected + offset),
                seqs.Select(sent => sent.Seq).Order());
            expected += Parallel;
        }

        Assert.Equal(expected, await cluster.LastSeqAsync(conversation));
        Assert.Equal(
            $"1,{expected},{expected}",
            await QueryAsync($"""
                SELECT concat_ws(',', min(seq), max(seq), count(DISTINCT seq)) FROM messaging.messages
                 WHERE conversation_id = '{conversation}'
                """));
    }

    [Theory]
    [InlineData(2, 100)]
    [InlineData(20, 20)]
    public async Task INV19_simultaneous_requests_with_one_client_msg_id_store_one_message(int copies, int rounds)
    {
        var sender = User.Create();
        var conversation = await cluster.CreateConversationAsync(sender.Id);

        for (var round = 1; round <= rounds; round++)
        {
            var clientMsgId = Cluster.NewId();

            var sent = await SendTogetherAsync(copies, _ => SendAsync(sender, conversation, clientMsgId));

            Assert.Single(sent, answer => answer.Status == HttpStatusCode.Created);
            Assert.Equal(copies - 1, sent.Count(answer => answer.Status == HttpStatusCode.OK));
            Assert.Single(sent.Select(answer => answer.Id).Distinct());
            Assert.All(sent, answer => Assert.Equal(round, answer.Seq));
            Assert.Equal(round, await cluster.LastSeqAsync(conversation));
        }
    }

    [Fact]
    public async Task INV10_holds_when_new_messages_and_resends_and_outsiders_are_mixed()
    {
        const int Rounds = 20;
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        var stored = 0;

        for (var round = 0; round < Rounds; round++)
        {
            var repeated = Cluster.NewId();
            var sent = await SendTogetherAsync(40, index => (index % 4) switch
            {
                0 => SendAsync(alice, conversation, Cluster.NewId()),
                1 => SendAsync(bob, conversation, Cluster.NewId()),
                2 => SendAsync(alice, conversation, repeated),
                _ => SendAsync(outsider, conversation, Cluster.NewId()),
            });

            stored += 21; // 10 + 10 new messages and one that was sent ten times.
            Assert.Equal(10, sent.Count(answer => answer.Status == HttpStatusCode.NotFound));
            Assert.Equal(stored, await cluster.LastSeqAsync(conversation));
        }

        Assert.Equal(
            $"{stored},{stored}",
            await QueryAsync($"""
                SELECT concat_ws(',', max(seq), count(*)) FROM messaging.messages WHERE conversation_id = '{conversation}'
                """));
        // One event per message, and none for what was rolled back.
        Assert.Equal(
            $"{stored},{stored}",
            await QueryAsync($"""
                SELECT concat_ws(',', count(*), count(DISTINCT payload ->> 'seq')) FROM platform.outbox_events
                 WHERE aggregate_id = '{conversation}'
                """));
    }

    [Fact]
    public async Task INV12_a_member_removed_meanwhile_gets_no_seq_after_the_removal()
    {
        const int Rounds = 20;
        for (var round = 0; round < Rounds; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());
            var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);

            // The removal takes the same row lock as a send, as in data-model §2.2.
            var removal = cluster.ExecuteAsync($"""
                BEGIN;
                UPDATE messaging.conversations SET membership_version = membership_version + 1 WHERE id = '{conversation}';
                UPDATE messaging.conversation_members
                   SET left_at_seq = GREATEST(1, (SELECT last_seq FROM messaging.conversations WHERE id = '{conversation}'))
                 WHERE conversation_id = '{conversation}' AND user_id = '{bob.Id}';
                COMMIT;
                """);
            await Task.WhenAll(
                removal, SendTogetherAsync(10, _ => SendAsync(bob, conversation, Cluster.NewId())));

            Assert.Equal("0", await QueryAsync($"""
                SELECT count(*)::text FROM messaging.messages m JOIN messaging.conversation_members c USING (conversation_id)
                 WHERE conversation_id = '{conversation}' AND c.user_id = m.sender_id AND m.seq > c.left_at_seq
                """));
        }
    }

    private Task<string?> QueryAsync(string sql) => PostgreSqlFixture.QueryAsync<string>(
        cluster.AdminConnectionString, sql, TestContext.Current.CancellationToken);

    /// <summary>Starts all requests before it waits for the first answer.</summary>
    private static Task<Answer[]> SendTogetherAsync(int count, Func<int, Task<Answer>> send) =>
        Task.WhenAll(Enumerable.Range(0, count).Select(send));

    private async Task<Answer> SendAsync(User sender, Guid conversation, Guid clientMsgId)
    {
        using var response = await cluster.SendContentAsync(
            sender, conversation, Cluster.TextBody("x", clientMsgId), _api);
        var body = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        return response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK
            ? new Answer(response.StatusCode, body.GetProperty("id").GetGuid(), body.GetProperty("seq").GetInt64())
            : new Answer(response.StatusCode, Guid.Empty, 0);
    }

    private sealed record Answer(HttpStatusCode Status, Guid Id, long Seq);
}
