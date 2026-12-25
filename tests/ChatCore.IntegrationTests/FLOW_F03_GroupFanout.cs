using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Platform.Realtime;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>
/// Flow F03: who gets a message of a group in realtime. The member list comes from Valkey, and only the one of the right
/// version may be used (ADR-0005 §2, RV-006, TH-02).
/// </summary>
public sealed class FLOW_F03_GroupFanout(Cluster cluster) : IClassFixture<Cluster>
{
    private const int Rounds = 15;

    private IDatabase Valkey => cluster.Api.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();

    private IRecipients Recipients => cluster.Api.Services.GetRequiredService<IRecipients>();

    [Fact]
    public async Task Cached_list_of_the_same_version_is_used()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await SentAsync(alice, group);
        await DeliveredAsync(group);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway2, carol);
        // Not the truth, so that it shows where the list comes from.
        await WriteCacheAsync(group, await VersionAsync(group), alice, bob);

        await SentAsync(alice, group);

        Assert.Equal(3, SeqOf(await ofBob.ReceiveAsync()));
        Assert.Empty(await ofCarol.DrainAsync());
        Assert.InRange((await Valkey.KeyTimeToLiveAsync(Key(group)))!.Value, TimeSpan.Zero, TimeSpan.FromHours(1));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task Cached_list_of_another_version_is_not_used_but_replaced(int difference)
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await SentAsync(alice, group);
        await DeliveredAsync(group);
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);
        var version = await VersionAsync(group);
        await WriteCacheAsync(group, version + difference, alice, bob);

        await SentAsync(alice, group);

        Assert.Equal(3, SeqOf(await ofCarol.ReceiveAsync()));
        Assert.Equal((version, 3), await ReadCacheAsync(group));
    }

    [Fact]
    public async Task Somebody_who_was_removed_gets_nothing_although_the_cache_still_has_them()
    {
        var (alice, bob, carol) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await SentAsync(alice, group);
        var before = await VersionAsync(group);
        await DeliveredAsync(group);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway1, carol);
        await cluster.RemovedAsync(alice, group, bob);
        Assert.Equal([3], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(ofCarol, 1));
        // As if the api that removed Bob had not written the new list.
        await WriteCacheAsync(group, before, alice, bob, carol);

        await SentAsync(alice, group);

        Assert.Equal([4], await FLOW_F02_SendAcrossGateways.ReceiveSeqsAsync(ofCarol, 1));
        // The removal itself, and membership.changed.
        await ofBob.ReceiveAsync();
        await ofBob.ReceiveAsync();
        Assert.Empty(await ofBob.DrainAsync());
    }

    [Fact]
    public async Task Whoever_is_removed_or_added_while_messages_are_sent_gets_exactly_their_part()
    {
        // Two processes of the api, each with its own queue, over one cache.
        var other = cluster.Start("api", cluster.ConnectionStringWithPool(20));
        var (cut, seen) = (0, 0);
        for (var round = 0; round < Rounds; round++)
        {
            var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
            var group = await cluster.CreateGroupAsync(alice, bob, carol);
            await DeliveredAsync(group);
            await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
            await using var ofDave = await RealtimeClient.ConnectAsync(cluster.Gateway2, dave);

            var sending = Enumerable.Range(0, 12).Select(number => SendAsync(number)).ToArray();
            var removing = cluster.RemovedAsync(alice, group, bob);
            var adding = cluster.AddedAsync(alice, group, dave);
            var sendingMore = Enumerable.Range(0, 12).Select(number => SendAsync(number)).ToArray();
            await Task.WhenAll([.. sending, removing, adding, .. sendingMore]);
            // A last message after everything else, to know that the queues are done.
            await SentAsync(alice, group);

            var last = await cluster.LastSeqAsync(group);
            var leftAt = await cluster.QueryAsync<long>(
                $"SELECT left_at_seq FROM messaging.conversation_members WHERE conversation_id = '{group}' AND user_id = '{bob.Id}'");
            var joinedAt = await cluster.QueryAsync<long>(
                $"SELECT joined_at_seq FROM messaging.conversation_members WHERE conversation_id = '{group}' AND user_id = '{dave.Id}'");
            Assert.Equal(Range(2, leftAt), await MessagesAsync(ofBob, (int)leftAt - 1));
            Assert.Equal(Range(joinedAt + 1, last), await MessagesAsync(ofDave, (int)(last - joinedAt)));
            (cut, seen) = (cut + (int)(last - leftAt), seen + (int)leftAt - 2);

            async Task SendAsync(int number)
            {
                using var response = await cluster.SendContentAsync(
                    carol, group, Cluster.TextBody("x"), number % 2 == 0 ? other : null);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            }
        }

        // Otherwise the test did not see the race.
        Assert.True(cut > Rounds && seen > 0, $"{seen} before a removal, {cut} after it");

        static IEnumerable<long> Range(long first, long last) =>
            Enumerable.Range((int)first, (int)(last - first + 1)).Select(seq => (long)seq);
    }

    [Fact]
    public async Task Message_whose_delivery_is_late_goes_to_the_members_of_its_own_moment()
    {
        var (alice, bob, dave) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await SentAsync(alice, group);
        var version = await VersionAsync(group);
        await cluster.RemovedAsync(alice, group, bob);
        await cluster.AddedAsync(alice, group, dave);

        // Twice: read, and with the newer list in the cache.
        foreach (var _ in (int[])[1, 2])
        {
            Assert.Equivalent(
                new[] { alice.Id, bob.Id },
                await Recipients.FindAsync(group, 2, version, TestContext.Current.CancellationToken),
                strict: true);
        }

        Assert.Equivalent(
            new[] { alice.Id, dave.Id },
            await Recipients.FindAsync(group, 5, await VersionAsync(group), TestContext.Current.CancellationToken),
            strict: true);
        Assert.Equal((await VersionAsync(group), 2), await ReadCacheAsync(group));
    }

    [Fact]
    public async Task Group_across_two_gateways_costs_one_entry_for_each()
    {
        var alice = User.Create();
        var members = Enumerable.Range(0, 8).Select(_ => User.Create()).ToArray();
        var group = await cluster.CreateGroupAsync(alice, members);
        await DeliveredAsync(group);
        var clients = new List<RealtimeClient>();
        foreach (var (member, index) in members.Select((member, index) => (member, index)))
        {
            clients.Add(await RealtimeClient.ConnectAsync(index % 2 == 0 ? cluster.Gateway1 : cluster.Gateway2, member));
        }

        var routes = await Task.WhenAll(members.Select(member => Valkey.HashValuesAsync(GatewayKeys.Routes(member.Id))));
        var gateways = routes.SelectMany(values => values).Select(value => Route.Parse(value)!.Value.GatewayId).Distinct().ToArray();
        Assert.Equal(2, gateways.Length);
        var before = await LengthsAsync();

        await SentAsync(alice, group);
        foreach (var client in clients)
        {
            Assert.Equal(2, SeqOf(await client.ReceiveAsync()));
            await client.DisposeAsync();
        }

        Assert.Equal(before.Select(length => length + 1), await LengthsAsync());

        async Task<long[]> LengthsAsync() =>
            await Task.WhenAll(gateways.Select(gateway => Valkey.StreamLengthAsync(GatewayKeys.Stream(gateway))));
    }

    [Fact]
    public async Task Change_of_a_message_reaches_everybody_who_can_read_it()
    {
        var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await SentAsync(alice, group); // 2
        await cluster.RemovedAsync(alice, group, bob);
        await cluster.AddedAsync(alice, group, dave);
        await DeliveredAsync(group);
        await using var ofAlice = await RealtimeClient.ConnectAsync(cluster.Gateway1, alice);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var ofCarol = await RealtimeClient.ConnectAsync(cluster.Gateway2, carol);
        await using var ofDave = await RealtimeClient.ConnectAsync(cluster.Gateway2, dave);
        await cluster.ExecuteAsync(AT_FR072_Changes.Change(group, seq: 2, modSeq: 1));
        var store = cluster.Api.Services.GetRequiredService<IMessageStore>();
        var message = Assert.Single(await store.ReadAsync(group, 2, 2, TestContext.Current.CancellationToken));

        // As STORY-0310, 0311 and 0313 will do it after their commit.
        await cluster.Api.Services.GetRequiredService<RealtimeUpdates>().MessageUpdatedAsync(
            message, "edited", TimeProvider.System.GetUtcNow(), TestContext.Current.CancellationToken);

        foreach (var client in (RealtimeClient[])[ofAlice, ofBob, ofCarol])
        {
            var frame = await client.ReceiveAsync();
            Assert.Equal("message.updated", frame.GetProperty("type").GetString());
            var data = frame.GetProperty("data");
            Assert.Equal((2, 1), (data.GetProperty("seq").GetInt64(), data.GetProperty("mod_seq").GetInt64()));
            Assert.Equal("edited", data.GetProperty("change").GetString());
            // SEC-021.
            Assert.Equal(
                client == ofAlice ? JsonValueKind.String : JsonValueKind.Null,
                data.GetProperty("message").GetProperty("client_msg_id").ValueKind);
        }

        Assert.Empty(await ofDave.DrainAsync()); // The message is from before he came (BR-008).
    }

    [Fact]
    public async Task Change_of_a_conversation_reaches_all_devices_of_the_people_it_concerns()
    {
        var (alice, bob, outsider) = (User.Create(), User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await DeliveredAsync(group);
        await using var phone = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);
        await using var laptop = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob.OnAnotherDevice());
        await using var ofAlice = await RealtimeClient.ConnectAsync(cluster.Gateway1, alice);
        await using var ofOutsider = await RealtimeClient.ConnectAsync(cluster.Gateway1, outsider);

        // As STORY-0206 and STORY-0207 will do it after their commit.
        await cluster.Api.Services.GetRequiredService<RealtimeUpdates>().ConversationUpdatedAsync(
            Cluster.WorkspaceId, group, [bob.Id, outsider.Id], TimeProvider.System.GetUtcNow(), TestContext.Current.CancellationToken);

        foreach (var client in (RealtimeClient[])[phone, laptop])
        {
            var frame = await client.ReceiveAsync();
            Assert.Equal("conversation.updated", frame.GetProperty("type").GetString());
            Assert.Equal(
                (await cluster.InboxItemAsync(bob, group)).GetRawText(),
                frame.GetProperty("data").GetProperty("conversation").GetRawText());
        }

        Assert.Empty(await ofAlice.DrainAsync());
        Assert.Empty(await ofOutsider.DrainAsync());
    }

    [Fact]
    public async Task Change_of_a_direct_conversation_names_the_other_person()
    {
        var (alice, bob) = (User.Create(), User.Create());
        using var opened = await cluster.CallAsync(
            HttpMethod.Post, "/v1/conversations/direct", alice, new { user_id = bob.Id });
        var conversation = (await FLOW_F02_SendAcrossGateways.ReadAsync(opened)).GetProperty("id").GetGuid();
        await DeliveredAsync(conversation);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        await cluster.Api.Services.GetRequiredService<RealtimeUpdates>().ConversationUpdatedAsync(
            Cluster.WorkspaceId, conversation, [bob.Id], TimeProvider.System.GetUtcNow(), TestContext.Current.CancellationToken);

        Assert.Equal(
            (await cluster.InboxItemAsync(bob, conversation)).GetRawText(),
            (await ofBob.ReceiveAsync()).GetProperty("data").GetProperty("conversation").GetRawText());
    }

    [Fact]
    public async Task Cache_that_does_not_work_stops_no_delivery()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var group = await cluster.CreateGroupAsync(alice, bob);
        await SentAsync(alice, group);
        await WriteCacheAsync(group, await VersionAsync(group), alice, bob);
        await DeliveredAsync(group);
        await using var ofBob = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        await Valkey.HashSetAsync(Key(group), "members", "nonsense");
        await SentAsync(alice, group);
        Assert.Equal(3, SeqOf(await ofBob.ReceiveAsync()));

        // Valkey refuses to read and to write the entry.
        await Valkey.KeyDeleteAsync(Key(group));
        await Valkey.StringSetAsync(Key(group), "of another type");
        await SentAsync(alice, group);
        Assert.Equal(4, SeqOf(await ofBob.ReceiveAsync()));
    }

    private static string Key(Guid group) => $"conv:members:{group}";

    private static long SeqOf(JsonElement frame) =>
        frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64();

    /// <summary>The seqs of the next messages, whatever their order (realtime-protocol §7), and that no other one follows.</summary>
    private static async Task<IEnumerable<long>> MessagesAsync(RealtimeClient client, int count)
    {
        var seqs = new List<long>();
        while (seqs.Count < count)
        {
            Collect(await client.ReceiveAsync());
        }

        foreach (var frame in await client.DrainAsync())
        {
            Collect(frame);
        }

        return seqs.Order();

        void Collect(JsonElement frame)
        {
            if (frame.GetProperty("type").GetString() == "message.new")
            {
                seqs.Add(SeqOf(frame));
            }
        }
    }

    private async Task SentAsync(User sender, Guid group)
    {
        using var response = await cluster.SendAsync(sender, group, "x");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private Task<long> VersionAsync(Guid group) =>
        cluster.QueryAsync<long>($"SELECT membership_version FROM messaging.conversations WHERE id = '{group}'");

    /// <summary>
    /// Waits for the delivery of everything that was sent before: who connects now must not get it, and it writes the cache.
    /// </summary>
    private async Task DeliveredAsync(Guid group)
    {
        var last = await cluster.LastSeqAsync(group);
        for (var attempt = 0; !await Valkey.KeyExistsAsync(GatewayKeys.FanoutDone(group, last)); attempt++)
        {
            Assert.True(attempt < 500, "The message was not delivered in 10 s.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private async Task WriteCacheAsync(Guid group, long version, params User[] members)
    {
        await DeliveredAsync(group);
        await Valkey.HashSetAsync(
            Key(group),
            [new("version", version), new("members", JsonSerializer.Serialize(members.Select(member => member.Id)))]);
    }

    private async Task<(long Version, int Members)> ReadCacheAsync(Guid group)
    {
        var entry = await Valkey.HashGetAsync(Key(group), ["version", "members"]);
        return ((long)entry[0], JsonSerializer.Deserialize<Guid[]>((string)entry[1]!)!.Length);
    }
}
