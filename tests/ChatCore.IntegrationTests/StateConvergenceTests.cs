using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ChatCore.Messaging.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>
/// State convergence (test-strategy §2): records what one person sees over REST before and after an action, and the frames
/// they get in between. The sync engine of the web client replays the files and has to end in the same state
/// (web/src/sync/convergence.test.ts). A file that is no longer what the api does fails the test; to write it again, run the
/// class with CHATCORE_RECORD=1.
/// </summary>
public sealed partial class StateConvergenceTests(Cluster cluster) : IClassFixture<Cluster>
{
    private static readonly JsonSerializerOptions _readable =
        new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What happens, seen by Bob, who is a member of a group of Alice with Carol. Dave is not.</summary>
    private static readonly Dictionary<string, Func<Cluster, Scene, Task>> _actions = new()
    {
        ["text"] = (cluster, it) => SentAsync(cluster, it.Alice, it.Group),
        ["text-from-my-other-device"] = (cluster, it) => SentAsync(cluster, it.Bob.OnAnotherDevice(), it.Group),
        ["system.group_created"] = (cluster, it) => cluster.CreateGroupAsync(it.Alice, it.Bob),
        ["system.member_added"] = (cluster, it) => cluster.AddedAsync(it.Alice, it.Group, it.Dave),
        ["system.member_added-me-again"] = (cluster, it) => cluster.AddedAsync(it.Alice, it.OldGroup, it.Bob),
        ["system.member_removed"] = (cluster, it) => cluster.RemovedAsync(it.Alice, it.Group, it.Carol),
        ["system.member_removed-me"] = (cluster, it) => cluster.RemovedAsync(it.Alice, it.Group, it.Bob),
        ["system.member_left"] = (cluster, it) => cluster.RemovedAsync(it.Carol, it.Group, it.Carol),
        ["system.role_changed"] = (cluster, it) => cluster.RoleChangedAsync(it.Alice, it.Group, it.Carol, "admin"),
        ["system.role_changed-me"] = (cluster, it) => cluster.RoleChangedAsync(it.Alice, it.Group, it.Bob, "admin"),
        ["system.owner_transferred"] = (cluster, it) => cluster.RoleChangedAsync(it.Alice, it.Group, it.Carol, "owner"),
        ["system.owner_transferred-to-me"] = (cluster, it) => cluster.RoleChangedAsync(it.Alice, it.Group, it.Bob, "owner"),
    };

    public static TheoryData<string> Actions => [.. _actions.Keys];

    [Fact]
    public void Every_message_type_has_a_case()
    {
        var types = cluster.Api.Services.GetServices<IMessageTypeHandler>().Select(handler => handler.Type);

        Assert.Empty(types.Except(_actions.Keys));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task The_recorded_case_is_what_the_api_does(string name)
    {
        var scene = await CreateSceneAsync();
        var before = await StateAsync(scene.Bob);
        await using var socket = await RealtimeClient.ConnectAsync(cluster.Gateway1, scene.Bob);

        await _actions[name](cluster, scene);

        // A change of my own membership brings membership.changed as well.
        var frames = new List<JsonElement>();
        for (var expected = name.Contains("-me", StringComparison.Ordinal) ? 2 : 1; expected > 0; expected--)
        {
            frames.Add(await socket.ReceiveAsync());
        }

        frames.AddRange(await socket.DrainAsync());
        var recorded = Normalize(new JsonObject
        {
            ["user_id"] = scene.Bob.Id.ToString(),
            ["before"] = before,
            // Without what belongs to the connection. The order is not promised (realtime-protocol §7), so it is fixed here.
            ["frames"] = new JsonArray([.. frames
                .Select(frame => new JsonObject
                {
                    ["type"] = frame.GetProperty("type").GetString(),
                    ["data"] = JsonNode.Parse(frame.GetProperty("data").GetRawText()),
                })
                .OrderBy(frame => (string?)frame["type"], StringComparer.Ordinal)]),
            ["after"] = await StateAsync(scene.Bob),
        });

        var file = Path.Combine(FolderOf(), $"{name}.json");
        if (Environment.GetEnvironmentVariable("CHATCORE_RECORD") == "1")
        {
            Directory.CreateDirectory(FolderOf());
            await File.WriteAllTextAsync(file, recorded, TestContext.Current.CancellationToken);
        }

        Assert.True(File.Exists(file), $"There is no {file}: run this class with CHATCORE_RECORD=1.");
        var stored = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        Assert.Equal(stored.ReplaceLineEndings("\n"), recorded);
    }

    private async Task<Scene> CreateSceneAsync()
    {
        var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
        var oldGroup = await cluster.CreateGroupAsync(alice, bob, carol);
        await SentAsync(cluster, alice, oldGroup);
        await cluster.RemovedAsync(alice, oldGroup, bob);
        await SentAsync(cluster, alice, oldGroup);
        var group = await cluster.CreateGroupAsync(alice, bob, carol);
        await SentAsync(cluster, bob, group);
        await SentAsync(cluster, alice, group);
        return new Scene(alice, bob, carol, dave, group, oldGroup);
    }

    private static async Task SentAsync(Cluster cluster, User sender, Guid conversation)
    {
        using var response = await cluster.SendAsync(sender, conversation, "x");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>The list of conversations and the messages of each, as a client reads them.</summary>
    private async Task<JsonObject> StateAsync(User reader)
    {
        using var inbox = await cluster.GetAsync(reader, "/v1/sync/inbox");
        var conversations = JsonNode.Parse(
            (await FLOW_F02_SendAcrossGateways.ReadAsync(inbox)).GetProperty("items").GetRawText())!.AsArray();
        var messages = new JsonObject();
        foreach (var conversation in conversations)
        {
            var id = (string)conversation!["id"]!;
            var history = await cluster.HistoryAsync(reader, Guid.Parse(id));
            messages[id] = new JsonArray([.. history.Select(message => JsonNode.Parse(message.GetRawText()))]);
        }

        return new JsonObject { ["conversations"] = conversations, ["messages"] = messages };
    }

    /// <summary>
    /// The same text for every run: IDs are numbered as they come, and each moment becomes a second in the order in which the
    /// moments were.
    /// </summary>
    private static string Normalize(JsonObject recorded)
    {
        var text = recorded.ToJsonString(_readable);
        var ids = new Dictionary<string, string>();
        text = Identifier().Replace(text, match =>
        {
            var id = match.Value.Replace("-", "", StringComparison.Ordinal);
            if (!ids.TryGetValue(id, out var number))
            {
                ids.Add(id, number = $"00000000-0000-7000-8000-{ids.Count + 1:D12}");
            }

            return match.Value.Contains('-', StringComparison.Ordinal)
                ? number : number.Replace("-", "", StringComparison.Ordinal);
        });
        text = PersonName().Replace(text, "Person");
        var moments = Moment().Matches(text)
            .Select(match => match.Value)
            .Distinct()
            .OrderBy(moment => DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture))
            .Select((moment, index) => (moment, index))
            .ToDictionary(each => each.moment, each => $"2026-01-01T00:00:{each.index:D2}Z");
        return Moment().Replace(text, match => moments[match.Value]) + "\n";
    }

    private static string FolderOf([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "StateConvergence"));

    [GeneratedRegex("[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}")]
    private static partial Regex Identifier();

    [GeneratedRegex("(?<=\")Person [0-9a-f]{4}(?=\")")]
    private static partial Regex PersonName();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z")]
    private static partial Regex Moment();

    private sealed record Scene(User Alice, User Bob, User Carol, User Dave, Guid Group, Guid OldGroup);
}
