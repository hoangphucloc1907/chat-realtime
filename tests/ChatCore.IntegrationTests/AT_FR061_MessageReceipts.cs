using System.Net;

namespace ChatCore.IntegrationTests;

/// <summary>
/// FR-061, BR-015: <c>GET …/messages/{id}/receipts</c> tells who has received and who has read one message, and hides what
/// <c>GET …/receipts</c> and the frames hide.
/// </summary>
public sealed class AT_FR061_MessageReceipts(RepairSystem servers) : IClassFixture<RepairSystem>
{
    private TestSystem System => servers.System;

    [Fact]
    public async Task Everybody_who_can_read_a_message_learns_who_has_received_and_read_it()
    {
        var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
        var group = await System.CreateConversationAsync(alice.Id, bob.Id, carol.Id, dave.Id);
        await System.FillAsync(group, alice, 3);
        await MoveAsync(group, alice, delivered: 3, read: 3);
        await MoveAsync(group, bob, delivered: 3, read: 2);
        await MoveAsync(group, carol, delivered: 2, read: 1);

        // The author is never in it; somebody else who asks is.
        foreach (var reader in (User[])[alice, bob, dave])
        {
            Assert.Equal(new Answer([bob, carol], [bob, carol]), await AskAsync(reader, group, seq: 1));
            Assert.Equal(new Answer([bob, carol], [bob]), await AskAsync(reader, group, seq: 2));
            Assert.Equal(new Answer([bob], []), await AskAsync(reader, group, seq: 3));
        }
    }

    [Fact]
    public async Task Group_of_50_gets_names_and_one_of_51_only_numbers()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var small = await System.CreateConversationAsync([.. people[..50].Select(person => person.Id)]);
        var large = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        foreach (var group in (Guid[])[small, large])
        {
            await System.FillAsync(group, people[0], 1);
            foreach (var reader in people[1..50])
            {
                await MoveAsync(group, reader, delivered: 1, read: reader == people[1] ? 0 : 1);
            }
        }

        Assert.Equal(new Answer(people[1..50], people[2..50]), await AskAsync(people[0], small, seq: 1));
        // Also about a message of somebody else.
        foreach (var reader in (User[])[people[0], people[50]])
        {
            using var response = await GetAsync(reader, large, await IdAsync(large, 1));
            var body = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
            Assert.Equal(["delivered_count", "read_count"], body.EnumerateObject().Select(field => field.Name));
            Assert.Equal((49, 48), (body.GetProperty("delivered_count").GetInt32(), body.GetProperty("read_count").GetInt32()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Who_has_left_has_not_accepted_or_joined_later_is_neither_named_nor_counted(bool isLarge)
    {
        var people = Enumerable.Range(0, isLarge ? 56 : 6).Select(_ => User.Create()).ToArray();
        var (author, former, pending, declined, late, reader) =
            (people[0], people[1], people[2], people[3], people[4], people[5]);
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, author, 2);
        foreach (var person in people[1..6])
        {
            await MoveAsync(group, person, delivered: 2, read: 2);
        }

        await System.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET left_at_seq = 2, left_at = now()
             WHERE conversation_id = '{group}' AND user_id = '{former.Id}';
            UPDATE messaging.conversations SET member_count = member_count - 1 WHERE id = '{group}';
            UPDATE messaging.conversation_members SET request_state = 'pending'
             WHERE conversation_id = '{group}' AND user_id = '{pending.Id}';
            UPDATE messaging.conversation_members SET request_state = 'declined'
             WHERE conversation_id = '{group}' AND user_id = '{declined.Id}';
            UPDATE messaging.conversation_members SET joined_at_seq = 1
             WHERE conversation_id = '{group}' AND user_id = '{late.Id}'
            """);

        if (isLarge)
        {
            Assert.Equal((1, 1), await CountsAsync(author, group, seq: 1));
            Assert.Equal((2, 2), await CountsAsync(author, group, seq: 2));
        }
        else
        {
            Assert.Equal(new Answer([reader], [reader]), await AskAsync(author, group, seq: 1));
            Assert.Equal(new Answer([late, reader], [late, reader]), await AskAsync(author, group, seq: 2));
        }

        // Nobody learns about a message from before their time that it exists.
        using var ofLate = await GetAsync(late, group, await IdAsync(group, 1));
        Assert.Equal(HttpStatusCode.NotFound, ofLate.StatusCode);
        using var ofFormer = await GetAsync(former, group, await IdAsync(group, 1));
        Assert.Equal(HttpStatusCode.NotFound, ofFormer.StatusCode);
    }

    [Fact]
    public async Task Message_that_is_not_there_or_that_nobody_wrote_has_no_receipts()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob); // 1, a system message.
        var other = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(other, bob, 1);

        foreach (var message in (Guid[])[await IdAsync(group, 1), await IdAsync(other, 1), Cluster.NewId()])
        {
            using var response = await GetAsync(alice, group, message);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task Asking_counts_like_a_sync_and_there_is_no_answer_while_the_feature_is_off()
    {
        var alice = User.Create();
        var group = await System.CreateConversationAsync(alice.Id, User.Create().Id);
        await System.FillAsync(group, alice, 1);
        var message = await IdAsync(group, 1);
        await using var limited = System.Start(
            "api", ("RateLimits:SyncPerUser:Permits", "1"), ("RateLimits:SyncPerUser:Seconds", "3600"));
        using var first = await GetAsync(alice, group, message, limited);
        using var second = await GetAsync(alice, group, message, limited);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);

        await using var off = System.Start("api", ("Features:messaging.receipts", "false"));
        using var response = await GetAsync(alice, group, message, off);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private Task<HttpResponseMessage> GetAsync(User reader, Guid conversation, Guid message, RoleHost? api = null) =>
        System.CallAsync(
            HttpMethod.Get, $"/v1/conversations/{conversation}/messages/{message}/receipts", reader, body: null, api: api);

    private async Task<Guid> IdAsync(Guid conversation, long seq) => Guid.Parse((await System.QueryAsync<string>(
        $"SELECT id::text FROM messaging.messages WHERE conversation_id = '{conversation}' AND seq = {seq}"))!);

    /// <summary>The names; the numbers have to say the same.</summary>
    private async Task<Answer> AskAsync(User reader, Guid conversation, long seq)
    {
        using var response = await GetAsync(reader, conversation, await IdAsync(conversation, seq));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        var (delivered, read) = (Ids("delivered_user_ids"), Ids("read_user_ids"));
        Assert.Equal(body.GetProperty("delivered_count").GetInt32(), delivered.Length);
        Assert.Equal(body.GetProperty("read_count").GetInt32(), read.Length);
        return new Answer(delivered, read);

        Guid[] Ids(string field) => [.. body.GetProperty(field).EnumerateArray().Select(id => id.GetGuid())];
    }

    private async Task<(int Delivered, int Read)> CountsAsync(User reader, Guid conversation, long seq)
    {
        using var response = await GetAsync(reader, conversation, await IdAsync(conversation, seq));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        return (body.GetProperty("delivered_count").GetInt32(), body.GetProperty("read_count").GetInt32());
    }

    private Task MoveAsync(Guid conversation, User person, long delivered, long read) => System.ExecuteAsync($"""
        UPDATE messaging.conversation_members SET last_delivered_seq = {delivered}, last_read_seq = {read}
         WHERE conversation_id = '{conversation}' AND user_id = '{person.Id}'
        """);

    /// <summary>Compared without the order of the people.</summary>
    private sealed record Answer(string Delivered, string Read)
    {
        public Answer(IEnumerable<User> delivered, IEnumerable<User> read)
            : this(delivered.Select(person => person.Id).ToArray(), read.Select(person => person.Id).ToArray())
        {
        }

        public Answer(Guid[] delivered, Guid[] read)
            : this(string.Join(' ', delivered.Order()), string.Join(' ', read.Order()))
        {
        }
    }
}
