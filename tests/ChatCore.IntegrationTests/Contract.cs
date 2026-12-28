using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LateApexEarlySpeed.Json.Schema;
using YamlDotNet.Serialization;

namespace ChatCore.IntegrationTests;

/// <summary>
/// docs/03-design/contracts as executable checks (STORY-0006). <see cref="RoleHost"/> and <see cref="RealtimeClient"/>
/// apply them to everything the server sends, so every integration test is a contract test as well.
/// </summary>
public sealed partial class Contract
{
    private const string Definitions = "#/$defs/";
    private readonly JsonObject _openApi;
    private readonly JsonObject _asyncApi;
    private readonly JsonObject _schemas = [];
    private readonly JsonObject _closedSchemas = [];
    private readonly Dictionary<string, string> _clientFrames = [];
    private readonly Dictionary<string, string> _serverFrames = [];
    private readonly ConcurrentDictionary<(string Schema, bool Closed), JsonValidator> _validators = new();

    private Contract(string folder)
    {
        _openApi = ReadYaml(Path.Combine(folder, "openapi.yaml"));
        _asyncApi = ReadYaml(Path.Combine(folder, "asyncapi.yaml"));
        AddSchemas(_openApi["components"]!["schemas"]!);
        AddSchemas(_asyncApi["components"]!["schemas"]!);
        foreach (var file in Directory.GetFiles(Path.Combine(folder, "schemas"), "*.json"))
        {
            AddSchemas(ParseWithLocalReferences(File.ReadAllText(file))["$defs"]!);
        }

        DescribeUnknownBlocks();
        foreach (var (name, schema) in _schemas)
        {
            _closedSchemas[name] = Close(schema!, isPart: false);
            _closedSchemas["open:" + name] = Close(schema!, isPart: true);
        }

        foreach (var (_, operation) in _asyncApi["operations"]!.AsObject())
        {
            var isFromClient = (string?)operation!["action"] == "receive";
            AddFrames(operation, isFromClient ? _clientFrames : _serverFrames);
            if (operation["reply"] is { } reply)
            {
                AddFrames(reply, _serverFrames);
            }
        }
    }

    public static Contract Current { get; } = new(Path.Combine(AppContext.BaseDirectory, "contracts"));

    /// <summary>Method and path template of every operation, for example "GET /v1/me".</summary>
    public IEnumerable<string> Operations =>
        from path in _openApi["paths"]!.AsObject()
        from operation in path.Value!.AsObject()
        where operation.Key != "parameters"
        select $"{operation.Key.ToUpperInvariant()} {path.Key}";

    /// <summary>Whether the operation, for example "GET /v1/me", needs an access token and accepts nothing in its place.</summary>
    public bool NeedsAccessToken(string operation)
    {
        var parts = operation.Split(' ');
        var security = (_openApi["paths"]![parts[1]]![parts[0].ToLowerInvariant()]!["security"] ?? _openApi["security"])!.AsArray();
        return security.Count > 0 && security.All(way => way!.AsObject().ContainsKey("bearerAuth"));
    }

    /// <summary>
    /// Checks what a client sends more strictly than the server does (api-guidelines §1): a field that the contract does
    /// not have is an error, because it is probably misspelled.
    /// </summary>
    public void CheckRequest(string schema, object body) =>
        AssertValid(Find(schema, JsonSerializer.Serialize(body), isClosed: true), $"the request body {schema}");

    public void CheckClientFrame(string type, string text)
    {
        // The server ignores unknown frames, and tests send some (ADR-0016).
        if (_clientFrames.TryGetValue(type, out var schema))
        {
            AssertValid(Find(schema, text, isClosed: true), $"the client frame {type}");
        }
    }

    public void CheckServerFrame(string text) => AssertValid(FindInServerFrame(text), "a server frame");

    /// <summary>The differences between a frame and the contract, without exceptions.</summary>
    public IReadOnlyList<string> FindInServerFrame(string text)
    {
        var type = (string?)JsonNode.Parse(text)!["type"] ?? "";
        return _serverFrames.TryGetValue(type, out var schema)
            ? Find(schema, text)
            : [$"the frame type '{type}' is not in asyncapi.yaml"];
    }

    /// <summary>The differences between an entry of the stream of a gateway and the contract.</summary>
    public IReadOnlyList<string> FindInGatewayEntry(IReadOnlyDictionary<string, string> fields) =>
        Find("GatewayDelivery", JsonSerializer.Serialize(fields), isClosed: true);

    /// <summary>The same for an entry that tells the gateway to do something.</summary>
    public IReadOnlyList<string> FindInGatewayControl(IReadOnlyDictionary<string, string> fields) =>
        Find("GatewayControl", JsonSerializer.Serialize(fields), isClosed: true);

    /// <summary>The same for an entry of <c>cmd:receipts</c>, whose numbers are text on the stream.</summary>
    public IReadOnlyList<string> FindInReceiptCommand(IReadOnlyDictionary<string, string> fields) =>
        Find(
            "ReceiptCommand",
            JsonSerializer.Serialize(fields.ToDictionary(
                field => field.Key,
                field => field.Key.EndsWith("_seq", StringComparison.Ordinal)
                    ? (object)long.Parse(field.Value, CultureInfo.InvariantCulture) : field.Value)),
            isClosed: true);

    /// <summary>The differences between a published event and the contract, envelope and data.</summary>
    public IReadOnlyList<string> FindInEvent(string text)
    {
        var cloudEvent = JsonNode.Parse(text)!;
        var schema = ((string?)cloudEvent["dataschema"] ?? "").Split('/')[^1];
        return
        [
            .. Find("CloudEvent", text),
            .. _schemas.ContainsKey(schema)
                ? Find(schema, cloudEvent["data"]?.ToJsonString() ?? "null")
                : [$"dataschema: '{schema}' is not in events.schema.json"],
        ];
    }

    /// <summary>The differences between an answer and openapi.yaml.</summary>
    public IReadOnlyList<string> FindInResponse(string method, string path, int status, string? mediaType, string body)
    {
        // A path without parameters comes before one with them, as OpenAPI says: /sessions/revoke-others is no session_id.
        var item = _openApi["paths"]!.AsObject()
            .Where(entry => Matches(entry.Key, path))
            .OrderBy(entry => entry.Key.Count(character => character == '{'))
            .FirstOrDefault().Value;
        if (item?[method.ToLowerInvariant()] is not { } operation)
        {
            return status is 404 or 405 ? [] : [$"{method} {path} is not in openapi.yaml"];
        }

        if (operation["responses"]![$"{status}"] is not { } response)
        {
            return [$"the status {status} is not in openapi.yaml"];
        }

        var content = Resolve(response)["content"];
        if (content is null)
        {
            return body.Length == 0 ? [] : ["a body where openapi.yaml has none"];
        }

        if (body.Length == 0)
        {
            return ["no body where openapi.yaml has one"];
        }

        return content[mediaType ?? ""]?["schema"] is { } schema
            ? Find(schema, body)
            : [$"the media type '{mediaType}' is not in openapi.yaml"];
    }

    public static void AssertValid(IReadOnlyList<string> differences, string subject) =>
        Assert.True(differences.Count == 0, $"Not as in the contract, {subject}: {string.Join("; ", differences)}");

    private IReadOnlyList<string> Find(string schema, string json, bool isClosed = false) =>
        Validate(
            json,
            _validators.GetOrAdd((schema, isClosed), _ => CreateValidator(new JsonObject { ["$ref"] = Definitions + schema }, isClosed)));

    private IReadOnlyList<string> Find(JsonNode schema, string json) =>
        Validate(json, _validators.GetOrAdd((schema.ToJsonString(), false), _ => CreateValidator(schema, isClosed: false)));

    private static IReadOnlyList<string> Validate(string json, JsonValidator validator)
    {
        var result = validator.Validate(json);
        return result.IsValid
            ? []
            : [.. result.ValidationErrors.Select(error => $"{error.InstanceLocation} {error.Keyword}: {error.ErrorMessage}")];
    }

    private JsonValidator CreateValidator(JsonNode schema, bool isClosed)
    {
        var document = schema.DeepClone().AsObject();
        document["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        document["$defs"] = (isClosed ? _closedSchemas : _schemas).DeepClone();
        return new JsonValidator(document.ToJsonString());
    }

    private void AddSchemas(JsonNode schemas)
    {
        foreach (var (name, schema) in schemas.AsObject())
        {
            _schemas.Add(name, schema!.DeepClone()); // Throws when two files use the same name.
        }
    }

    /// <summary>
    /// For a client every block with a type is an UnknownBlock, also a broken text block. From our own server, a block of
    /// a known type has to match the schema of that type.
    /// </summary>
    private void DescribeUnknownBlocks()
    {
        var known = _schemas["ContentBlock"]!["anyOf"]!.AsArray()
            .Select(block => _schemas[((string)block!["$ref"]!)[Definitions.Length..]]!["properties"]!["type"]!["const"])
            .Where(type => type is not null)
            .Select(type => type!.DeepClone());
        _schemas["UnknownBlock"]!["properties"]!["type"]!["not"] = new JsonObject { ["enum"] = new JsonArray([.. known]) };
    }

    private void AddFrames(JsonNode operation, Dictionary<string, string> frames)
    {
        foreach (var reference in operation["messages"]!.AsArray())
        {
            // The internal streams are no frames.
            if (((string)reference!["$ref"]!).StartsWith("#/channels/realtime/", StringComparison.Ordinal))
            {
                var message = ResolveIn(_asyncApi, ResolveIn(_asyncApi, reference));
                frames[(string)message["name"]!] = ((string)message["payload"]!["$ref"]!)[Definitions.Length..];
            }
        }
    }

    private JsonNode Resolve(JsonNode node) => ResolveIn(_openApi, node);

    private static JsonNode ResolveIn(JsonNode document, JsonNode node) =>
        (string?)node["$ref"] is { } reference
            ? reference.Split('/').Skip(1).Aggregate(document, (parent, key) => parent[key]!)
            : node;

    /// <summary>The same schema, but every object refuses fields it does not describe.</summary>
    /// <param name="schema">Not changed.</param>
    /// <param name="isPart">Whether it is one part of an allOf, which cannot know the fields of the others.</param>
    private static JsonNode Close(JsonNode schema, bool isPart)
    {
        if (schema is JsonArray list)
        {
            return new JsonArray([.. list.Select(item => item is null ? null : Close(item, isPart))]);
        }

        if (schema is not JsonObject source)
        {
            return schema.DeepClone();
        }

        var closed = new JsonObject();
        foreach (var (key, value) in source)
        {
            closed[key] = key switch
            {
                "$ref" when isPart => ((string)value!).Replace(Definitions, Definitions + "open:", StringComparison.Ordinal),
                _ when value is null => null,
                _ => Close(value, isPart: key == "allOf"),
            };
        }

        closed.Remove("additionalProperties");
        if (!isPart && (source["properties"] is JsonObject || source["allOf"] is JsonArray))
        {
            closed["unevaluatedProperties"] = false;
        }

        return closed;
    }

    private static bool Matches(string template, string path)
    {
        var (expected, actual) = (template.Split('/'), path.Split('/'));
        return expected.Length == actual.Length
            && expected.Zip(actual).All(pair => pair.First.StartsWith('{') || pair.First == pair.Second);
    }

    private static JsonObject ReadYaml(string file)
    {
        var content = new DeserializerBuilder().WithAttemptingUnquotedStringTypeDeserialization().Build()
            .Deserialize(File.ReadAllText(file));
        return ParseWithLocalReferences(new SerializerBuilder().JsonCompatible().Build().Serialize(content));
    }

    /// <summary>All schemas are put into one document, so a reference to one in another file points into $defs.</summary>
    private static JsonObject ParseWithLocalReferences(string json) =>
        JsonNode.Parse(SchemaReference().Replace(json, $"\"{Definitions}"))!.AsObject();

    [GeneratedRegex(@"""[^""]*#/(\$defs|components/schemas)/")]
    private static partial Regex SchemaReference();
}

/// <summary>Compares every answer below /v1 with openapi.yaml.</summary>
internal sealed class ContractHandler : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var path = request.RequestUri!.AbsolutePath;
        if (path.StartsWith("/v1/", StringComparison.Ordinal))
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            var (method, status) = (request.Method.Method, (int)response.StatusCode);
            Contract.AssertValid(
                Contract.Current.FindInResponse(
                    method,
                    path,
                    status,
                    response.Content.Headers.ContentType?.MediaType,
                    await response.Content.ReadAsStringAsync(cancellationToken)),
                $"{method} {path} {status}");
        }

        return response;
    }
}
