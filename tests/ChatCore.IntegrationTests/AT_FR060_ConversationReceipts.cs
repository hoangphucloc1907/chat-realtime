using System.Net;
using System.Text.Json;
using static ChatCore.IntegrationTests.Receipts;

namespace ChatCore.IntegrationTests;

/// <summary>
/// FR-060 and OQ-038: <c>GET …/receipts</c> tells a client that loads a conversation what the frames would have told it, and
/// hides what they hide.
/// </summary>
public sealed class AT_FR060_ConversationReceipts(RepairSystem servers) : IClassFixture<RepairSystem>
{
    private TestSystem System => servers.System;

    [Fact]
    public async Task Pointers_of_the_other_person_in_a_1_1()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 3);
        await MoveAsync(conversation, bob, delivered: 3, read: 2);

        Assert.Equal([$"{bob.Id} 3/2"], await PointersOfOthersAsync(alice, conversation));
        Assert.Equal([$"{alice.Id} 0/0"], await PointersOfOthersAsync(bob, conversation));
    }

    [Fact]
    public async Task Group_of_50_gets_the_pointers_of_everybody_and_one_of_51_only_numbers()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var small = await System.CreateConversationAsync([.. people[..50].Select(person => person.Id)]);
        var large = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        foreach (var group in (Guid[])[small, large])
        {
            await System.FillAsync(group, people[0], 2);
            await MoveAsync(group, people[1], delivered: 2, read: 1);
            await MoveAsync(group, people[2], delivered: 1, read: 0);
        }

        var pointers = await PointersOfOthersAsync(people[0], small);
        Assert.Equal(49, pointers.Length);
        Assert.Contains($"{people[1].Id} 2/1", pointers);
        Assert.Contains($"{people[2].Id} 1/0", pointers);

        using var response = await GetAsync(people[0], large);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.All(people, person => Assert.DoesNotContain($"{person.Id}", body, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["1 2/1", "2 1/0"], await CountsAsync(people[0], large));
    }

    [Fact]
    public async Task Numbers_are_only_about_messages_of_the_caller()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, people[0], 101);
        await WrittenByAsync(group, people[1], seq: 101);
        await MoveAsync(group, people[2], delivered: 101, read: 101);

        // The newest 100 of the conversation are 2 to 101.
        Assert.Equal(
            Enumerable.Range(2, 99).Select(seq => $"{seq} 1/1"), await CountsAsync(people[0], group));
        Assert.Equal(["101 1/1"], await CountsAsync(people[1], group));
        Assert.Empty(await CountsAsync(people[2], group));
    }

    [Fact]
    public async Task Former_member_is_not_named_and_gets_no_answer()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob, carol); // 1
        await System.RemovedAsync(alice, group, carol); // 2

        Assert.Equal([$"{bob.Id} 0/0"], await PointersOfOthersAsync(alice, group));
        using var ofCarol = await GetAsync(carol, group);
        Assert.Equal(HttpStatusCode.NotFound, ofCarol.StatusCode);
    }

    [Fact]
    public async Task Somebody_who_joins_starts_at_the_message_about_it()
    {
        var (alice, bob, dave) = (User.Create(), User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob); // 1
        await System.SentAsync(alice, group, "Before"); // 2
        await System.AddedAsync(alice, group, dave); // 3

        Assert.Equal(Sorted($"{bob.Id} 0/0", $"{dave.Id} 2/2"), Sorted(await PointersOfOthersAsync(alice, group)));
        // They cannot read what was written before, but whoever was there can see where they are, as with the frames.
        Assert.Equal(Sorted($"{alice.Id} 3/3", $"{bob.Id} 0/0"), Sorted(await PointersOfOthersAsync(dave, group)));
    }

    [Fact]
    public async Task Former_members_and_people_who_have_not_accepted_are_not_counted()
    {
        var people = Enumerable.Range(0, 55).Select(_ => User.Create()).ToArray();
        var (author, former, pending, declined, reader) = (people[0], people[1], people[2], people[3], people[4]);
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, author, 1);
        foreach (var person in people[1..5])
        {
            await MoveAsync(group, person, delivered: 1, read: 1);
        }

        await System.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET left_at_seq = 1, left_at = now()
             WHERE conversation_id = '{group}' AND user_id = '{former.Id}';
            UPDATE messaging.conversations SET member_count = member_count - 1 WHERE id = '{group}'
            """);
        await RequestAsync(group, pending, "pending");
        await RequestAsync(group, declined, "declined");

        Assert.Equal(["1 1/1"], await CountsAsync(author, group));

        // The frame says the same when the next reader comes.
        await using var ofAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, author, Capability);
        using var read = await System.ReportAsync(people[5], group, new { read_seq = 1 });
        var item = Assert.Single(
            (await ofAuthor.ReceiveAsync()).GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("1 2/2", Describe(item, "delivered_count", "read_count", "seq"));
        Assert.Equal(["1 2/2"], await CountsAsync(author, group));
    }

    [Fact]
    public async Task Somebody_who_joined_after_a_message_is_not_counted_as_its_reader()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, people[0], 2);
        await System.ExecuteAsync($"""
            UPDATE messaging.conversation_members SET joined_at_seq = 1, last_delivered_seq = 2, last_read_seq = 2
             WHERE conversation_id = '{group}' AND user_id = '{people[1].Id}'
            """);

        Assert.Equal(["1 0/0", "2 1/1"], await CountsAsync(people[0], group));
    }

    [Theory]
    [InlineData("pending", false)]
    [InlineData("declined", false)]
    [InlineData("accepted", true)]
    public async Task Stranger_learns_nothing_before_the_request_is_accepted(string state, bool isTold)
    {
        var (stranger, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(stranger.Id, bob.Id);
        await System.FillAsync(conversation, stranger, 1);
        await MoveAsync(conversation, bob, delivered: 1, read: 1);
        await RequestAsync(conversation, bob, state);

        Assert.Equal(isTold ? [$"{bob.Id} 1/1"] : [], await PointersOfOthersAsync(stranger, conversation));
    }

    [Fact]
    public async Task Archived_conversation_looks_like_one_that_does_not_exist()
    {
        var alice = User.Create();
        var group = await System.CreateConversationAsync(alice.Id, User.Create().Id);
        await System.ExecuteAsync($"UPDATE messaging.conversations SET status = 'archived' WHERE id = '{group}'");

        using var response = await GetAsync(alice, group);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>State convergence (test-strategy §2): the old answer and the frames give the new answer.</summary>
    [Fact]
    public async Task Frames_lead_to_the_same_pointers_as_loading_again()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await System.CreateConversationAsync(alice.Id, bob.Id, carol.Id);
        await System.FillAsync(group, alice, 5);
        await using var ofAlice = await RealtimeClient.ConnectAsync(System.Gateway1, alice, Capability);
        var known = (await ItemsAsync(alice, group, "items")).ToDictionary(
            item => item.GetProperty("user_id").GetGuid(),
            item => (Delivered: Number(item, "last_delivered_seq"), Read: Number(item, "last_read_seq")));

        using var delivered = await System.ReportAsync(bob, group, new { delivered_seq = 4 });
        using var read = await System.ReportAsync(bob, group, new { read_seq = 3 });
        using var beyond = await System.ReportAsync(carol, group, new { read_seq = 99 });
        await System.PointersBecomeAsync(group, bob, "4/3");
        await System.PointersBecomeAsync(group, carol, "5/5");
        await System.SentAsync(carol, group, "Answer"); // 6
        await System.AppliedAsync();
        foreach (var frame in await ofAlice.DrainAsync())
        {
            var data = frame.GetProperty("data");
            var (person, pointers) = TypeOf(frame) == "message.new"
                ? (data.GetProperty("message").GetProperty("sender_id").GetGuid(), Both(Number(data.GetProperty("message"), "seq")))
                : (data.GetProperty("receipt").GetProperty("user_id").GetGuid(),
                    (Number(data.GetProperty("receipt"), "last_delivered_seq"), Number(data.GetProperty("receipt"), "last_read_seq")));
            var before = known[person];
            known[person] = (Math.Max(before.Delivered, pointers.Item1), Math.Max(before.Read, pointers.Item2));
        }

        Assert.Equal(Sorted($"{bob.Id} 4/3", $"{carol.Id} 6/6"), Sorted(await PointersOfOthersAsync(alice, group)));
        Assert.Equal(
            Sorted([.. known.Select(person => $"{person.Key} {person.Value.Delivered}/{person.Value.Read}")]),
            Sorted(await PointersOfOthersAsync(alice, group)));

        static (long, long) Both(long seq) => (seq, seq);
    }

    /// <summary>The same for the numbers of a large group.</summary>
    [Fact]
    public async Task Frames_lead_to_the_same_numbers_as_loading_again()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, people[0], 3);
        await using var ofAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, people[0], Capability);
        var known = (await ItemsAsync(people[0], group, "counts")).ToDictionary(
            item => Number(item, "seq"),
            item => (Delivered: Number(item, "delivered_count"), Read: Number(item, "read_count")));
        string[] Known() => [.. known.OrderBy(each => each.Key).Select(each => $"{each.Key} {each.Value.Delivered}/{each.Value.Read}")];
        Assert.Equal(["1 0/0", "2 0/0", "3 0/0"], Known());

        foreach (var reader in people[1..5])
        {
            using var read = await System.ReportAsync(reader, group, new { read_seq = 2, delivered_seq = 3 });
        }

        while (!Known().SequenceEqual(["1 4/4", "2 4/4", "3 4/0"]))
        {
            // Without these numbers the next line fails after its time limit.
            foreach (var item in (await ofAuthor.ReceiveAsync()).GetProperty("data").GetProperty("items").EnumerateArray())
            {
                var before = known[Number(item, "seq")];
                known[Number(item, "seq")] = (
                    Math.Max(before.Delivered, Number(item, "delivered_count")),
                    Math.Max(before.Read, Number(item, "read_count")));
            }
        }

        Assert.Equal(Known(), await CountsAsync(people[0], group));
    }

    [Fact]
    public async Task Asking_counts_like_a_sync()
    {
        await using var api = System.Start(
            "api", ("RateLimits:SyncPerUser:Permits", "1"), ("RateLimits:SyncPerUser:Seconds", "3600"));
        var bob = User.Create();
        var conversation = await System.CreateConversationAsync(bob.Id);

        using var first = await GetAsync(bob, conversation, api);
        using var second = await GetAsync(bob, conversation, api);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task While_the_feature_is_off_there_is_no_answer()
    {
        await using var api = System.Start("api", ("Features:messaging.receipts", "false"));
        var bob = User.Create();
        var conversation = await System.CreateConversationAsync(bob.Id);

        using var response = await GetAsync(bob, conversation, api);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private Task<HttpResponseMessage> GetAsync(User reader, Guid conversation, RoleHost? api = null) =>
        System.CallAsync(HttpMethod.Get, $"/v1/conversations/{conversation}/receipts", reader, body: null, api: api);

    /// <summary>The entries of the field, which has to be the only one.</summary>
    private async Task<JsonElement[]> ItemsAsync(User reader, Guid conversation, string field)
    {
        using var response = await GetAsync(reader, conversation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var only = Assert.Single((await FLOW_F02_SendAcrossGateways.ReadAsync(response)).EnumerateObject());
        Assert.Equal(field, only.Name);
        return [.. only.Value.EnumerateArray()];
    }

    /// <summary>"user delivered/read" of each.</summary>
    private async Task<string[]> PointersOfOthersAsync(User reader, Guid conversation) =>
        [.. (await ItemsAsync(reader, conversation, "items"))
            .Select(item => Describe(item, "last_delivered_seq", "last_read_seq", "user_id"))];

    /// <summary>"seq delivered/read" of each.</summary>
    private async Task<string[]> CountsAsync(User reader, Guid conversation) =>
        [.. (await ItemsAsync(reader, conversation, "counts"))
            .Select(item => Describe(item, "delivered_count", "read_count", "seq"))];

    private static string Describe(JsonElement item, string delivered, string read, string key) =>
        $"{item.GetProperty(key)} {Number(item, delivered)}/{Number(item, read)}";

    private static long Number(JsonElement item, string field) => item.GetProperty(field).GetInt64();

    private static string? TypeOf(JsonElement frame) => frame.GetProperty("type").GetString();

    private static string[] Sorted(params string[] lines) => [.. lines.Order(StringComparer.Ordinal)];

    private Task MoveAsync(Guid conversation, User person, long delivered, long read) => System.ExecuteAsync($"""
        UPDATE messaging.conversation_members SET last_delivered_seq = {delivered}, last_read_seq = {read}
         WHERE conversation_id = '{conversation}' AND user_id = '{person.Id}'
        """);

    private Task WrittenByAsync(Guid conversation, User author, long seq) => System.ExecuteAsync(
        $"UPDATE messaging.messages SET sender_id = '{author.Id}' WHERE conversation_id = '{conversation}' AND seq = {seq}");

    /// <summary>As STORY-0902 will do it (BR-019).</summary>
    private Task RequestAsync(Guid conversation, User person, string state) => System.ExecuteAsync(
        $"UPDATE messaging.conversation_members SET request_state = '{state}' WHERE conversation_id = '{conversation}' AND user_id = '{person.Id}'");
}
