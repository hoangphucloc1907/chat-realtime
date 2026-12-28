using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>What the tests about receipts have in common.</summary>
internal static class Receipts
{
    public const string Capability = "receipts.v1";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static Task ReadAsync(this RealtimeClient client, Guid conversation, long seq) =>
        client.SendAsync("mark_read", new { conversation_id = conversation, seq });

    public static Task DeliveredAsync(this RealtimeClient client, long seq, params Guid[] conversations) =>
        client.SendAsync(
            "ack_delivered", new { items = conversations.Select(conversation => new { conversation_id = conversation, seq }) });

    /// <summary>Messages 1 to <paramref name="count"/>, as if they had been sent long ago.</summary>
    public static Task FillAsync(this TestSystem system, Guid conversation, User sender, int count) =>
        system.ExecuteAsync($"""
            INSERT INTO messaging.messages (conversation_id, seq, id, workspace_id, sender_id, client_msg_id, type, content, fallback)
            SELECT '{conversation}', seq, gen_random_uuid(), '{Cluster.WorkspaceId}', '{sender.Id}', gen_random_uuid(), 'text',
                   '[]', 'x' FROM generate_series(1, {count}) AS seq;
            UPDATE messaging.conversations SET last_seq = {count} WHERE id = '{conversation}'
            """);

    /// <summary>"delivered/read" in the database.</summary>
    public static async Task<string> PointersAsync(this TestSystem system, Guid conversation, User person) =>
        (await system.QueryAsync<string>($"""
            SELECT concat(last_delivered_seq, '/', last_read_seq) FROM messaging.conversation_members
             WHERE conversation_id = '{conversation}' AND user_id = '{person.Id}'
            """))!;

    public static async Task PointersBecomeAsync(
        this TestSystem system, Guid conversation, User person, string expected, TimeSpan? limit = null)
    {
        var watch = Stopwatch.StartNew();
        while (await system.PointersAsync(conversation, person) is var actual && actual != expected)
        {
            Assert.True(watch.Elapsed < (limit ?? TimeSpan.FromSeconds(10)), $"The pointers are {actual}, not {expected}.");
            await Task.Delay(20, Token);
        }
    }

    /// <summary>
    /// Until everything that was reported before has been applied: a report about a conversation of its own is the last one.
    /// </summary>
    public static async Task AppliedAsync(this TestSystem system)
    {
        var somebody = User.Create();
        var conversation = await system.CreateConversationAsync(somebody.Id);
        await system.FillAsync(conversation, somebody, 1);
        using var response = await system.ReportAsync(somebody, conversation, new { read_seq = 1 });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await system.PointersBecomeAsync(conversation, somebody, "1/1");
    }

    public static Task<HttpResponseMessage> ReportAsync(
        this TestSystem system, User? reader, Guid conversation, object body, RoleHost? api = null) =>
        system.CallAsync(HttpMethod.Post, $"/v1/conversations/{conversation}/read", reader, body, api: api);

    /// <summary>The next frame, as "type conversation delivered/read", for a receipt with the person.</summary>
    public static async Task<string> NextAsync(this RealtimeClient client) => Describe(await client.ReceiveAsync());

    public static string Describe(JsonElement frame)
    {
        var (type, data) = (frame.GetProperty("type").GetString(), frame.GetProperty("data"));
        if (type is not ("read_marker" or "receipt"))
        {
            return frame.GetRawText();
        }

        var pointers = type == "receipt" ? data.GetProperty("receipt") : data;
        var person = type == "receipt" ? $" {pointers.GetProperty("user_id").GetGuid()}" : "";
        return $"{type}{person} {data.GetProperty("conversation_id").GetGuid()} "
            + $"{pointers.GetProperty("last_delivered_seq").GetInt64()}/{pointers.GetProperty("last_read_seq").GetInt64()}";
    }

    public static string Marker(Guid conversation, string pointers) => $"read_marker {conversation} {pointers}";

    public static string Receipt(Guid conversation, User person, string pointers) =>
        $"receipt {person.Id} {conversation} {pointers}";
}
