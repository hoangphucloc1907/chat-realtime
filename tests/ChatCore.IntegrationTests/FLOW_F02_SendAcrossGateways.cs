using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using ChatCore.Messaging.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ChatCore.IntegrationTests;

/// <summary>Flow F02: a message sent through the API reaches the devices on another gateway (FR-040, FR-041).</summary>
public sealed class FLOW_F02_SendAcrossGateways(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Message_reaches_the_recipient_on_the_other_gateway()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob);
        var clientMsgId = Cluster.NewId();

        using var response = await cluster.SendAsync(alice, conversation, "Xin chào 👋", clientMsgId);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var sent = await ReadAsync(response);
        Assert.Equal(1, sent.GetProperty("seq").GetInt64());
        Assert.Equal(clientMsgId, sent.GetProperty("client_msg_id").GetGuid());

        var frame = await bobSocket.ReceiveAsync();
        Assert.Equal("message.new", frame.GetProperty("type").GetString());
        var received = frame.GetProperty("data").GetProperty("message");
        Assert.Equal(sent.GetProperty("id").GetGuid(), received.GetProperty("id").GetGuid());
        Assert.Equal(1, received.GetProperty("seq").GetInt64());
        Assert.Equal(alice.Id, received.GetProperty("sender_id").GetGuid());
        Assert.Equal("Xin chào 👋", received.GetProperty("content")[0].GetProperty("text").GetString());
        // SEC-021: the client_msg_id of someone else is not shown.
        Assert.Equal(JsonValueKind.Null, received.GetProperty("client_msg_id").ValueKind);
    }

    [Fact]
    public async Task Own_other_device_receives_the_message_with_its_client_msg_id_and_the_sending_device_does_not()
    {
        var alice = User.Create();
        var tablet = alice.OnAnotherDevice();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        await using var sendingDevice = await RealtimeClient.ConnectAsync(cluster.Gateway1, alice);
        await using var otherDevice = await RealtimeClient.ConnectAsync(cluster.Gateway2, tablet);
        var clientMsgId = Cluster.NewId();

        using var response = await cluster.SendAsync(alice, conversation, "note", clientMsgId);

        var message = (await otherDevice.ReceiveAsync()).GetProperty("data").GetProperty("message");
        Assert.Equal(clientMsgId, message.GetProperty("client_msg_id").GetGuid());
        Assert.Empty(await sendingDevice.DrainAsync());
    }

    [Fact]
    public async Task Resending_the_same_client_msg_id_creates_no_duplicate()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob);
        var clientMsgId = Cluster.NewId();

        using var first = await cluster.SendAsync(alice, conversation, "once", clientMsgId);
        using var second = await cluster.SendAsync(alice, conversation, "once", clientMsgId);
        using var next = await cluster.SendAsync(alice, conversation, "next");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await ReadAsync(first)).GetRawText(), (await ReadAsync(second)).GetRawText());
        // The rejected insert gave its seq back (INV-10).
        Assert.Equal(2, (await ReadAsync(next)).GetProperty("seq").GetInt64());
        Assert.Equal(2, await cluster.LastSeqAsync(conversation));
        Assert.Equal([1, 2], await ReceiveSeqsAsync(bobSocket, 2));
        Assert.Empty(await bobSocket.DrainAsync());
    }

    [Theory]
    [InlineData("UPDATE messaging.conversation_members SET left_at_seq = 1 WHERE conversation_id = '{0}'")]
    [InlineData("UPDATE messaging.conversations SET status = 'archived' WHERE id = '{0}'")]
    public async Task Resending_returns_the_stored_message_even_when_the_sender_may_no_longer_write(string change)
    {
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        var clientMsgId = Cluster.NewId();
        using var first = await cluster.SendAsync(alice, conversation, "x", clientMsgId);
        await cluster.ExecuteAsync(change.Replace("{0}", conversation.ToString(), StringComparison.Ordinal));

        using var second = await cluster.SendAsync(alice, conversation, "x", clientMsgId);
        using var other = await cluster.SendAsync(alice, conversation, "y");

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await ReadAsync(first)).GetRawText(), (await ReadAsync(second)).GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task Acknowledged_messages_are_delivered_when_the_api_stops_right_afterwards()
    {
        // Slow enough that messages are left when the api stops, even on a fast machine. The time limits of the shutdown
        // never pass, even on a slow one: they are for a delivery that hangs, and this test is about one that goes on.
        var time = new TimeWithoutLimits();
        await using var system = cluster.Start("api", services => services
            .AddSingleton<TimeProvider>(time)
            .AddSingleton<IBeforeDeliverHook>(new SlowDelivery(TimeSpan.FromMilliseconds(20)))
            .Configure<HostOptions>(options => options.ShutdownTimeout = Timeout.InfiniteTimeSpan));
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var bobSocket = await RealtimeClient.ConnectAsync(cluster.Gateway2, bob);
        const int Count = 100;
        var responses = await Task.WhenAll(Enumerable.Range(0, Count).Select(_ =>
            cluster.SendContentAsync(alice, conversation, Cluster.TextBody("x"), system)));
        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));

        await system.DisposeAsync();

        Assert.Equal(
            Enumerable.Range(1, Count).Select(seq => (long)seq), (await ReceiveSeqsAsync(bobSocket, Count)).Order());
        Assert.Contains(TimeSpan.FromSeconds(10), time.Limits); // The api would not have waited forever.
    }

    [Fact]
    public async Task Same_client_msg_id_from_another_sender_is_another_message()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        var clientMsgId = Cluster.NewId();

        using var first = await cluster.SendAsync(alice, conversation, "a", clientMsgId);
        using var second = await cluster.SendAsync(bob, conversation, "b", clientMsgId);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(2, await cluster.LastSeqAsync(conversation));
    }

    [Fact]
    public async Task Message_is_stored_and_acknowledged_when_the_recipient_is_offline()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);

        using var response = await cluster.SendAsync(alice, conversation, "later");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await cluster.LastSeqAsync(conversation));
    }

    [Fact]
    public async Task Message_is_acknowledged_while_Valkey_is_unreachable()
    {
        // NFR-015: without Valkey only realtime is lost.
        await using var api = cluster.Start("api", ("Redis:Configuration", "127.0.0.1:1,connectTimeout=200"));
        var alice = User.Create();
        var conversation = await cluster.CreateConversationAsync(alice.Id);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/conversations/{conversation}/messages");
        request.Headers.Add("Authorization", $"Bearer {alice.Token}");
        request.Content = new StringContent(
            $$"""{"client_msg_id":"{{Cluster.NewId()}}","type":"text","content":[{"type":"text","text":"x"}]}""",
            System.Text.Encoding.UTF8,
            "application/json");

        using var response = await api.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    internal static async Task<IReadOnlyList<long>> ReceiveSeqsAsync(RealtimeClient client, int count)
    {
        var seqs = new List<long>();
        while (seqs.Count < count)
        {
            var frame = await client.ReceiveAsync();
            if (frame.GetProperty("type").GetString() == "resync_required")
            {
                continue; // The gateway had lost its connection to Valkey.
            }

            seqs.Add(frame.GetProperty("data").GetProperty("message").GetProperty("seq").GetInt64());
        }

        return seqs;
    }

    internal static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

    private sealed class SlowDelivery(TimeSpan delay) : IBeforeDeliverHook
    {
        public async ValueTask<DeliveryPlan> OnBeforeDeliverAsync(
            PersistedMessage message, DeliveryPlan plan, CancellationToken cancellationToken)
        {
            await Task.Delay(delay, TimeProvider.System, cancellationToken);
            return plan;
        }
    }

    /// <summary>The real time, but its timers never fire. Remembers what they were asked for.</summary>
    private sealed class TimeWithoutLimits : TimeProvider
    {
        public ConcurrentBag<TimeSpan> Limits { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Limits.Add(dueTime);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }
}
