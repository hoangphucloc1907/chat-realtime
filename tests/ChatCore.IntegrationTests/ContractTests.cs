using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0006: code and contracts match, and the checks in <see cref="Contract"/> notice when they do not.</summary>
public sealed partial class ContractTests(Cluster cluster, PostgreSqlFixture postgreSql) : IClassFixture<Cluster>
{
    private const string Id = "0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f";
    private const string Messages = $"/v1/conversations/{Id}/messages";
    private const string Problem = """{"type":"/problems/not-found","title":"Not found","status":404}""";

    private const string Page = $$"""
        {"items":[{"id":"{{Id}}","conversation_id":"{{Id}}","seq":1,"mod_seq":0,"sender_id":"{{Id}}","type":"text",
        "status":"completed","created_at":"2026-12-25T08:30:00.123Z","content":[{"type":"text","text":"x"}]}],
        "has_more_before":false,"has_more_after":false}
        """;

    [Fact]
    public void Every_endpoint_of_the_api_is_in_the_contract()
    {
        var endpoints = cluster.Api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => $"{method} {Constraint().Replace(endpoint.RoutePattern.RawText!, "")}"))
            .Where(operation => operation.Contains(" /v1/", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(endpoints);
        Assert.Empty(endpoints.Except(Contract.Current.Operations));
    }

    [Fact]
    public async Task Published_event_matches_its_schema()
    {
        await using var valkey = new ValkeyServer();
        await valkey.InitializeAsync();
        await using var system = await EventSystem.StartAsync(postgreSql, valkey);
        system.StartWorker(["search"]);
        var alice = User.Create();
        var conversation = await system.System.CreateConversationAsync(alice.Id);

        using var response = await system.System.SendAsync(alice, conversation, "Xin chào 👋");
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());

        await using var connection = await valkey.ConnectAsync();
        var entry = Assert.Single(await connection.GetDatabase().StreamRangeAsync(EventSystem.Stream));
        var text = (string)entry["event"]!;
        Assert.Empty(Contract.Current.FindInEvent(text));
        Assert.NotEmpty(Contract.Current.FindInEvent(text.Replace("\"message_id\"", "\"msg_id\"", StringComparison.Ordinal)));
        Assert.NotEmpty(Contract.Current.FindInEvent(text.Replace("MessageCreatedV1", "MessageCreatedV9", StringComparison.Ordinal)));
    }

    /// <summary>When this fails, code or contract was corrected: remove the exception in <see cref="Contract"/>.</summary>
    [Fact]
    public async Task Known_deviation_still_exists_ref_is_null_in_frames_that_answer_no_other()
    {
        await using var client = await RealtimeClient.OpenAsync(cluster.Gateway1, User.Create().Token);
        await client.SendTextAsync("""{"v":1}""");

        var frame = await client.ReceiveAsync();

        var difference = Assert.Single(Contract.Current.FindInServerFrame(frame.GetRawText()));
        Assert.StartsWith("/ref ", difference, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("\"seq\":1", "\"seq\":1,\"added\":true", true)] // Clients ignore it (ADR-0016).
    [InlineData("\"seq\":1", "\"seq\":\"1\"", false)]
    [InlineData("\"seq\":1,", "", false)]
    [InlineData("\"completed\"", "\"done\"", false)]
    [InlineData("\"text\":\"x\"", "\"txt\":\"x\"", false)]
    [InlineData("\"text\":\"x\"", "\"text\":1", false)]
    [InlineData("{\"type\":\"text\",\"text\"", "{\"type\":\"poll\",\"question\"", true)]
    [InlineData("08:30:00.123Z", "25:30", false)]
    [InlineData("\"has_more_after\":false", "\"has_more_after\":null", false)]
    public void Answer_that_differs_from_the_contract_is_noticed(string from, string to, bool isValid)
    {
        var body = from.Length == 0 ? Page : Page.Replace(from, to, StringComparison.Ordinal);

        var differences = Contract.Current.FindInResponse("GET", Messages, 200, "application/json", body);

        Assert.Equal(isValid, differences.Count == 0);
    }

    [Theory]
    [InlineData("GET", Messages, 404, "application/problem+json", Problem, true)]
    [InlineData("GET", Messages, 404, "application/json", Problem, false)]
    [InlineData("GET", Messages, 418, "application/problem+json", Problem, false)]
    [InlineData("GET", Messages, 200, "application/json", "", false)]
    [InlineData("GET", "/v1/unknown", 200, "application/json", "{}", false)]
    [InlineData("DELETE", $"/v1/me/sessions/{Id}", 204, null, "", true)]
    [InlineData("DELETE", $"/v1/me/sessions/{Id}", 204, null, "{}", false)]
    public void Status_media_type_and_path_belong_to_the_contract(
        string method, string path, int status, string? mediaType, string body, bool isValid) =>
        Assert.Equal(isValid, Contract.Current.FindInResponse(method, path, status, mediaType, body).Count == 0);

    [Fact]
    public void Misspelled_field_of_a_client_is_noticed_at_every_level()
    {
        var contract = Contract.Current;
        contract.CheckRequest("MessageDraft", Draft(new { type = "text", text = "x" }));
        contract.CheckClientFrame("hello", Hello("version"));

        Assert.ThrowsAny<Exception>(() => contract.CheckRequest("MessageDraft", Draft(new { type = "text", text = "x", mention = 1 })));
        Assert.ThrowsAny<Exception>(() => contract.CheckRequest(
            "MessageDraft", new { client_msg_id = Id, type = "text", content = Array.Empty<object>(), reply_to = 1 }));
        Assert.ThrowsAny<Exception>(() => contract.CheckClientFrame("hello", Hello("version\":\"1\",\"platform")));
        Assert.ThrowsAny<Exception>(() => contract.CheckClientFrame("ping", $$$"""{"v":1,"type":"ping","id":"{{{Id}}}","dat":{}}"""));

        static object Draft(object block) => new { client_msg_id = Id, type = "text", content = new[] { block } };
        static string Hello(string field) =>
            $$$"""{"v":1,"type":"hello","id":"{{{Id}}}","data":{"client":{"name":"web","{{{field}}}":"1"},"capabilities":[]}}""";
    }

    // "{conversation_id:guid}" is "{conversation_id}" in the contract.
    [GeneratedRegex(@":\w+(?=\})")]
    private static partial Regex Constraint();
}
