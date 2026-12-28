using System.Text.Json;
using static ChatCore.IntegrationTests.Receipts;

namespace ChatCore.IntegrationTests;

/// <summary>FR-060, flow F07: the others learn what somebody has received and read (ADR-0010, BR-015).</summary>
public sealed class AT_FR060_Receipts(RepairSystem servers) : IClassFixture<RepairSystem>
{
    private TestSystem System => servers.System;

    [Fact]
    public async Task Author_sees_delivered_and_then_read()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 2);
        await using var laptop = await RealtimeClient.ConnectAsync(System.Gateway1, alice, Capability);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway2, alice.OnAnotherDevice(), Capability);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway2, bob, Capability);

        await ofBob.DeliveredAsync(2, conversation);
        Assert.Equal(Receipt(conversation, bob, "2/0"), await laptop.NextAsync());
        Assert.Equal(Receipt(conversation, bob, "2/0"), await phone.NextAsync());

        await ofBob.ReadAsync(conversation, 2);
        Assert.Equal(Receipt(conversation, bob, "2/2"), await laptop.NextAsync());
        Assert.Equal(Receipt(conversation, bob, "2/2"), await phone.NextAsync());
        Assert.Empty(await ofBob.DrainAsync()); // Nobody gets a receipt about themselves.
    }

    [Fact]
    public async Task Client_that_does_not_know_receipts_gets_only_its_own_pointers()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await System.FillAsync(conversation, alice, 2);
        // On one gateway, so that both are targets of the same entry.
        await using var old = await RealtimeClient.ConnectAsync(System.Gateway1, alice);
        await using var current = await RealtimeClient.ConnectAsync(System.Gateway1, alice.OnAnotherDevice(), Capability);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);

        await ofBob.ReadAsync(conversation, 2);
        Assert.Equal(Receipt(conversation, bob, "2/2"), await current.NextAsync());
        Assert.Empty(await old.DrainAsync());

        await current.ReadAsync(conversation, 1);
        Assert.Equal(Marker(conversation, "1/1"), await old.NextAsync());
        Assert.Empty(await ofBob.DrainAsync());
    }

    [Fact]
    public async Task Everybody_in_a_group_of_50_is_told_who_has_read()
    {
        var people = Enumerable.Range(0, 50).Select(_ => User.Create()).ToArray();
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, people[0], 1);
        await using var ofAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, people[0], Capability);
        await using var ofAnother = await RealtimeClient.ConnectAsync(System.Gateway2, people[1], Capability);
        await using var reader = await RealtimeClient.ConnectAsync(System.Gateway1, people[2], Capability);

        await reader.ReadAsync(group, 1);

        Assert.Equal(Receipt(group, people[2], "1/1"), await ofAuthor.NextAsync());
        Assert.Equal(Receipt(group, people[2], "1/1"), await ofAnother.NextAsync());
    }

    [Fact]
    public async Task Authors_in_a_group_of_51_get_only_numbers()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, people[0], 2);
        await System.ExecuteAsync(
            $"UPDATE messaging.messages SET sender_id = '{people[1].Id}' WHERE conversation_id = '{group}' AND seq = 2");
        await using var ofAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, people[0], Capability);
        await using var ofSecond = await RealtimeClient.ConnectAsync(System.Gateway2, people[1], Capability);
        await using var ofReader = await RealtimeClient.ConnectAsync(System.Gateway1, people[2], Capability);

        foreach (var reader in people[2..12])
        {
            using var read = await System.ReportAsync(reader, group, new { read_seq = 1 });
        }

        await ofReader.DeliveredAsync(2, group);

        Assert.Equal((1, 10, 10), await LastCountAsync(ofAuthor, seq: 1, delivered: 10, read: 10));
        Assert.Equal((2, 1, 0), await LastCountAsync(ofSecond, seq: 2, delivered: 1, read: 0));
        await System.AppliedAsync();
        await Task.Delay(2_500, TestContext.Current.CancellationToken); // One more round of the numbers.
        // Not who has read, and nothing for people without messages.
        Assert.All(await ofAuthor.DrainAsync(), frame => Assert.Equal("receipt.summary", TypeOf(frame)));
        Assert.Empty(await ofReader.DrainAsync());
    }

    [Fact]
    public async Task Whoever_answers_in_a_large_group_counts_as_a_reader_without_reporting()
    {
        var people = Enumerable.Range(0, 51).Select(_ => User.Create()).ToArray();
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, people[0], 1);
        await using var ofAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, people[0], Capability);
        await using var other = await RealtimeClient.ConnectAsync(System.Gateway1, people[1].OnAnotherDevice(), Capability);

        await System.SentAsync(people[1], group, "Answer");

        Assert.Equal("message.new", TypeOf(await ofAuthor.ReceiveAsync()));
        Assert.Equal((1, 1, 1), await LastCountAsync(ofAuthor, seq: 1, delivered: 1, read: 1));
        // The other device moves its pointers with the message itself (F06).
        Assert.Equal("message.new", TypeOf(await other.ReceiveAsync()));
        Assert.DoesNotContain(await other.DrainAsync(), frame => TypeOf(frame) == "read_marker");
    }

    [Fact]
    public async Task Former_member_is_not_told_what_the_others_read()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob, carol); // 1
        await System.RemovedAsync(alice, group, carol); // 2
        await using var ofAlice = await RealtimeClient.ConnectAsync(System.Gateway1, alice, Capability);
        await using var ofCarol = await RealtimeClient.ConnectAsync(System.Gateway1, carol, Capability);
        // What was sent before may still be on its way.
        await System.AppliedAsync();
        await ofAlice.DrainAsync();
        await ofCarol.DrainAsync();

        using var read = await System.ReportAsync(bob, group, new { read_seq = 2 });

        Assert.Equal(Receipt(group, bob, "2/2"), await ofAlice.NextAsync());
        Assert.Empty(await ofCarol.DrainAsync());
    }

    [Fact]
    public async Task Former_members_of_a_large_group_are_not_counted_and_get_no_numbers()
    {
        var people = Enumerable.Range(0, 53).Select(_ => User.Create()).ToArray();
        var (author, formerAuthor, formerReader, reader) = (people[0], people[1], people[2], people[3]);
        var group = await System.CreateConversationAsync([.. people.Select(person => person.Id)]);
        await System.FillAsync(group, author, 2);
        await System.ExecuteAsync($"""
            UPDATE messaging.messages SET sender_id = '{formerAuthor.Id}' WHERE conversation_id = '{group}' AND seq = 2;
            UPDATE messaging.conversation_members SET left_at_seq = 2, left_at = now(), last_delivered_seq = 2, last_read_seq = 2
             WHERE conversation_id = '{group}' AND user_id IN ('{formerAuthor.Id}', '{formerReader.Id}');
            UPDATE messaging.conversations SET member_count = 51 WHERE id = '{group}'
            """);
        await using var ofAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, author, Capability);
        await using var ofFormerAuthor = await RealtimeClient.ConnectAsync(System.Gateway1, formerAuthor, Capability);

        using var read = await System.ReportAsync(reader, group, new { read_seq = 2 });

        var frame = await ofAuthor.ReceiveAsync();
        Assert.Equal("receipt.summary", TypeOf(frame));
        var item = Assert.Single(frame.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal(1, item.GetProperty("delivered_count").GetInt32());
        Assert.Equal(1, item.GetProperty("read_count").GetInt32());
        Assert.Empty(await ofFormerAuthor.DrainAsync());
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
        // As STORY-0902 will do it (BR-019).
        await System.ExecuteAsync(
            $"UPDATE messaging.conversation_members SET request_state = '{state}' WHERE conversation_id = '{conversation}' AND user_id = '{bob.Id}'");
        await using var ofStranger = await RealtimeClient.ConnectAsync(System.Gateway1, stranger, Capability);
        await using var phone = await RealtimeClient.ConnectAsync(System.Gateway1, bob.OnAnotherDevice(), Capability);

        using var read = await System.ReportAsync(bob, conversation, new { read_seq = 1 });

        Assert.Equal(Marker(conversation, "1/1"), await phone.NextAsync());
        if (isTold)
        {
            Assert.Equal(Receipt(conversation, bob, "1/1"), await ofStranger.NextAsync());
        }

        await System.AppliedAsync();
        Assert.Empty(await ofStranger.DrainAsync());
    }

    private static string? TypeOf(JsonElement frame) => frame.GetProperty("type").GetString();

    /// <summary>Reads summaries until these numbers arrive; more readers may come in several rounds.</summary>
    private static async Task<(long Seq, int Delivered, int Read)> LastCountAsync(
        RealtimeClient client, long seq, int delivered, int read)
    {
        while (true)
        {
            var frame = await client.ReceiveAsync();
            Assert.Equal("receipt.summary", TypeOf(frame));
            var item = Assert.Single(frame.GetProperty("data").GetProperty("items").EnumerateArray());
            var count = (
                item.GetProperty("seq").GetInt64(),
                item.GetProperty("delivered_count").GetInt32(),
                item.GetProperty("read_count").GetInt32());
            Assert.Equal(seq, count.Item1);
            if (count == (seq, delivered, read))
            {
                return count;
            }
        }
    }
}
