using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0006: code and contracts match, and the checks in <see cref="Contract"/> notice when they do not.</summary>
public sealed partial class ContractTests(Cluster cluster, PostgreSqlFixture postgreSql, ValkeyFixture valkey) : IClassFixture<Cluster>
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
        await using var server = new ValkeyServer();
        await server.InitializeAsync();
        await using var system = await EventSystem.StartAsync(postgreSql, server);
        system.StartWorker(["search"]);
        var alice = User.Create();
        var conversation = await system.System.CreateConversationAsync(alice.Id);

        using var response = await system.System.SendAsync(alice, conversation, "Xin chào 👋");
        await system.ConsumedByAsync("search", await system.OutboxIdsAsync());

        await using var connection = await server.ConnectAsync();
        var entry = Assert.Single(await connection.GetDatabase().StreamRangeAsync(EventSystem.Stream));
        var text = (string)entry["event"]!;
        Assert.Empty(Contract.Current.FindInEvent(text));
        Assert.NotEmpty(Contract.Current.FindInEvent(text.Replace("\"message_id\"", "\"msg_id\"", StringComparison.Ordinal)));
        Assert.NotEmpty(Contract.Current.FindInEvent(text.Replace("MessageCreatedV1", "MessageCreatedV9", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Entry_in_the_stream_of_a_gateway_matches_its_schema()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await cluster.CreateConversationAsync(alice.Id, bob.Id);
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, bob);

        using var response = await cluster.SendAsync(alice, conversation, "x");
        await client.ReceiveAsync();

        await using var connection = await valkey.ConnectAsync();
        var database = connection.GetDatabase();
        var entries = new List<StreamEntry>();
        await foreach (var key in connection.GetServers().Single().KeysAsync(pattern: "rt:gw:????????-*-????????????"))
        {
            entries.AddRange(await database.StreamRangeAsync(key));
        }

        // Other tests use the same server.
        var entry = entries.First(item => $"{item["payload"]}".Contains($"{conversation}", StringComparison.Ordinal));
        var fields = entry.Values.ToDictionary(field => $"{field.Name}", field => $"{field.Value}");
        Assert.Empty(Contract.Current.FindInGatewayEntry(fields));
        Assert.Empty(Contract.Current.FindInServerFrame(fields["payload"]));
        Assert.Equal($"{bob.DeviceId}", fields["targets"]);
    }

    [Theory]
    [InlineData("/v1/auth/register")]
    [InlineData("/v1/auth/verify-email")]
    [InlineData("/v1/auth/verify-email/check")]
    [InlineData("/v1/auth/login")]
    [InlineData("/v1/auth/password/forgot")]
    [InlineData("/v1/auth/password/reset")]
    [InlineData("/v1/auth/password/reset/check")]
    [InlineData("/v1/auth/password/change")]
    [InlineData(Messages)]
    public async Task Body_that_cannot_be_read_is_refused_as_the_contract_says(string path)
    {
        // ContractHandler checks the answers.
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await PostAsync("x", "text/plain"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await PostAsync($"\"{new string('x', 70_000)}\"", "application/json"));

        async Task<HttpStatusCode> PostAsync(string body, string mediaType)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Content = new StringContent(body, Encoding.UTF8, mediaType);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", User.Create().Token);
            using var response = await cluster.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Ref_is_null_only_in_a_frame_that_answers_no_other()
    {
        await using var client = await RealtimeClient.OpenAsync(cluster.Gateway1, User.Create().Token);
        await client.SendTextAsync("""{"v":1}""");

        var frame = await client.ReceiveAsync(); // Compares it with the contract.

        Assert.Equal(JsonValueKind.Null, frame.GetProperty("ref").ValueKind);
        Assert.NotEmpty(Contract.Current.FindInServerFrame(
            $$$"""{"v":1,"type":"pong","id":"{{{Id}}}","ts":"2026-12-25T08:30:00Z","ref":null,"data":{"server_time":"2026-12-25T08:30:00Z"}}"""));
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
