using System.Net;
using System.Text;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>FR-040: rejected messages and object-level authorization (SEC-002, SEC-020).</summary>
public sealed class AT_FR040_SendText(Cluster cluster) : IClassFixture<Cluster>
{
    [Fact]
    public async Task Given_no_token_returns_401()
    {
        var conversation = await cluster.CreateConversationAsync(Cluster.NewId());

        using var response = await cluster.SendBodyAsync(null, conversation, Text("x"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ReadCodeAsync(response));
    }

    [Theory]
    [InlineData("outsider")]
    [InlineData("former member")]
    [InlineData("other workspace")]
    [InlineData("archived")]
    public async Task Given_no_right_to_see_the_conversation_returns_404_and_stores_nothing(string who)
    {
        var (owner, sender) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(
            who == "outsider" ? [owner.Id] : [owner.Id, sender.Id]);
        await cluster.ExecuteAsync(who switch
        {
            "former member" => $"UPDATE messaging.conversation_members SET left_at_seq = 1 WHERE user_id = '{sender.Id}'",
            "other workspace" => $"UPDATE messaging.conversations SET workspace_id = gen_random_uuid() WHERE id = '{conversation}'",
            "archived" => $"UPDATE messaging.conversations SET status = 'archived' WHERE id = '{conversation}'",
            _ => "SELECT 1",
        });

        using var response = await cluster.SendAsync(sender, conversation, "x");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", await ReadCodeAsync(response));
        Assert.Equal(0, await cluster.LastSeqAsync(conversation));
    }

    [Fact]
    public async Task Given_an_unknown_conversation_answers_like_a_forbidden_one()
    {
        using var response = await cluster.SendAsync(User.Create(), Cluster.NewId(), "x");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", await ReadCodeAsync(response));
    }

    [Theory]
    [InlineData(4000, HttpStatusCode.Created)]
    [InlineData(4001, HttpStatusCode.BadRequest)]
    public async Task Given_text_at_the_limit_of_BR009_counts_code_points(int length, HttpStatusCode expected)
    {
        var sender = User.Create();
        var conversation = await cluster.CreateConversationAsync(sender.Id);
        // Each emoji is one code point but two UTF-16 units.
        var text = string.Concat(Enumerable.Repeat("😀", length));

        using var response = await cluster.SendAsync(sender, conversation, text);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData('\u0001', 2725, HttpStatusCode.Created)] // 6 bytes each as JSON: 16,350 + 30 for the block
    [InlineData('\u0001', 2726, HttpStatusCode.BadRequest)]
    [InlineData('"', 4000, HttpStatusCode.Created)]
    [InlineData('\n', 4000, HttpStatusCode.Created)]
    public async Task Given_content_at_the_limit_of_16_KiB_counts_it_as_JSON(
        char character, int length, HttpStatusCode expected)
    {
        var sender = User.Create();
        var conversation = await cluster.CreateConversationAsync(sender.Id);

        using var response = await cluster.SendAsync(sender, conversation, new string(character, length));

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"type":"text","content":[{"type":"text","text":"x"}]}""", "/client_msg_id")]
    [InlineData("""{"client_msg_id":"ID","type":"text","content":[]}""", "/content")]
    [InlineData("""{"client_msg_id":"ID","type":"text"}""", "/content")]
    [InlineData("""{"client_msg_id":"ID","type":"text","content":[{"type":"text","text":""}]}""", "/content/0/text")]
    [InlineData("""{"client_msg_id":"ID","type":"text","content":[{"type":"text","text":"a\u0000b"}]}""", "/content/0/text")]
    [InlineData("""{"client_msg_id":"ID","type":"text","content":[{"type":"text"}]}""", "/content/0/text")]
    [InlineData("""{"client_msg_id":"ID","type":"text","content":[{"type":"html","text":"x"}]}""", "/content/0/type")]
    [InlineData("""{"client_msg_id":"ID","type":"system.member_added","content":[{"type":"text","text":"x"}]}""", "/type")]
    public async Task Given_an_invalid_field_returns_400_and_names_it(string body, string field)
    {
        using var response = await SendRawAsync(body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        Assert.Equal("validation_error", problem.GetProperty("code").GetString());
        Assert.Contains(
            field, problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("pointer").GetString()));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"client_msg_id":"ID","type":"text","content":[{"type":"text","text":"half \ud83d emoji"}]}""")]
    [InlineData("null")]
    [InlineData("""{"client_msg_id":"not a uuid","type":"text","content":[{"type":"text","text":"x"}]}""")]
    [InlineData("""{"client_msg_id":"ID","type":"text","type":"file","content":[{"type":"text","text":"x"}]}""")]
    public async Task Given_a_malformed_body_returns_400(string body)
    {
        using var response = await SendRawAsync(body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation_error", await ReadCodeAsync(response));
    }

    [Fact]
    public async Task Given_unknown_fields_ignores_and_does_not_store_them()
    {
        using var response = await SendRawAsync(
            """{"client_msg_id":"ID","type":"text","future":1,"content":[{"type":"text","text":"x","color":"red"}]}""");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetRawText();
        Assert.DoesNotContain("future", body, StringComparison.Ordinal);
        Assert.DoesNotContain("color", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Given_a_body_above_64_KiB_returns_413()
    {
        using var response = await SendRawAsync(JsonSerializer.Serialize(Text(new string('x', 70_000))));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendRawAsync(string body)
    {
        var sender = User.Create();
        var conversation = await cluster.CreateConversationAsync(sender.Id);
        return await cluster.SendContentAsync(sender, conversation, new StringContent(
            body.Replace("\"ID\"", $"\"{Cluster.NewId()}\"", StringComparison.Ordinal), Encoding.UTF8, "application/json"));
    }

    private static object Text(string text) =>
        new { client_msg_id = Cluster.NewId(), type = "text", content = new[] { new { type = "text", text } } };

    private static async Task<string?> ReadCodeAsync(HttpResponseMessage response) =>
        (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString();
}
