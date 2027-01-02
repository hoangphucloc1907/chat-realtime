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
public sealed partial class StateConvergenceTests(RepairSystem servers) : IClassFixture<RepairSystem>
{
    private const string InLargeGroup = "receipt.summary";
    private const string FileIsReady = "message.updated-attachments";

    private static readonly JsonSerializerOptions _readable =
        new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What happens, seen by Bob, who is a member of a group of Alice with Carol. Dave is not.</summary>
    private static readonly Dictionary<string, Func<TestSystem, Scene, Task>> _actions = new()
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
        ["read_marker"] = (cluster, it) => ReportedAsync(cluster, it.Bob.OnAnotherDevice(), it.Group, new { read_seq = 3 }),
        ["read_marker-delivered"] =
            (cluster, it) => ReportedAsync(cluster, it.Bob.OnAnotherDevice(), it.Group, new { delivered_seq = 3 }),
        ["receipt"] = (cluster, it) => ReportedAsync(cluster, it.Carol, it.Group, new { read_seq = 2, delivered_seq = 3 }),
        ["media"] = (cluster, it) => SentFileAsync(cluster, it.Alice, it.Group, "image/jpeg", "ready"),
        ["file"] = (cluster, it) => SentFileAsync(cluster, it.Alice, it.Group, "application/pdf", "ready"),
        [FileIsReady] = (cluster, it) => ReadyAsync(cluster, it.Group, it.File!.Value),
        ["conversation.updated-muted"] = (cluster, it) => MutedAsync(cluster, it.Bob.OnAnotherDevice(), it.Group),
        [InLargeGroup] = (cluster, it) => ReportedAsync(cluster, it.Carol, it.LargeGroup!.Value, new { read_seq = 2 }),
    };

    /// <summary>Everybody with a name in the scene.</summary>
    private User[] _people = [];

    private TestSystem System => servers.System;

    public static TheoryData<string> Actions => [.. _actions.Keys];

    [Fact]
    public void Every_message_type_has_a_case()
    {
        var types = System.Api.Services.GetServices<IMessageTypeHandler>().Select(handler => handler.Type);

        Assert.Empty(types.Except(_actions.Keys));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task The_recorded_case_is_what_the_api_does(string name)
    {
        var scene = await CreateSceneAsync(hasLargeGroup: name == InLargeGroup, hasFile: name == FileIsReady);
        var before = await StateAsync(scene.Bob);
        await using var socket = await RealtimeClient.ConnectAsync(System.Gateway1, scene.Bob, Receipts.Capability);

        await _actions[name](System, scene);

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

    private async Task<Scene> CreateSceneAsync(bool hasLargeGroup, bool hasFile)
    {
        var (alice, bob, carol, dave) = (User.Create(), User.Create(), User.Create(), User.Create());
        _people = [alice, bob, carol, dave];
        var oldGroup = await System.CreateGroupAsync(alice, bob, carol);
        await SentAsync(System, alice, oldGroup);
        await System.RemovedAsync(alice, oldGroup, bob);
        await SentAsync(System, alice, oldGroup);
        var group = await System.CreateGroupAsync(alice, bob, carol);
        await SentAsync(System, bob, group);
        await SentAsync(System, alice, group);
        // The last message of the group, so that the list shows it as well.
        Guid? file = hasFile ? await SentFileAsync(System, alice, group, "image/jpeg", "uploaded") : null;
        Guid? largeGroup = null;
        if (hasLargeGroup)
        {
            var others = Enumerable.Range(0, 48).Select(_ => User.Create().Id);
            largeGroup = await System.CreateConversationAsync([alice.Id, bob.Id, carol.Id, .. others]);
            await SentAsync(System, bob, largeGroup.Value);
            await SentAsync(System, bob, largeGroup.Value);
        }

        // An event of the scene must not be a frame of the action.
        await System.AllDeliveredAsync(oldGroup);
        await System.AllDeliveredAsync(group);
        if (largeGroup is { } large)
        {
            await System.AllDeliveredAsync(large);
        }

        // Whoever writes in a large group is counted a moment later, which must not be a frame of the action.
        await System.AppliedAsync();
        if (hasLargeGroup)
        {
            await Task.Delay(TimeSpan.FromSeconds(2.5), TestContext.Current.CancellationToken);
        }

        return new Scene(alice, bob, carol, dave, group, oldGroup, largeGroup, file);
    }

    /// <summary>A file as the upload and the processing leave it; here nothing has to be in the storage.</summary>
    private static async Task<Guid> SentFileAsync(
        TestSystem cluster, User sender, Guid conversation, string mime, string status)
    {
        var id = Cluster.NewId();
        await cluster.ExecuteAsync($"""
            INSERT INTO media.attachments
              (id, workspace_id, uploader_id, purpose, status, original_name, declared_mime, detected_mime, size_bytes, object_key,
               width, height)
            VALUES ('{id}', '{TestSystem.WorkspaceId}', '{sender.Id}', 'message', '{status}', 'x.y', '{mime}', '{mime}', 1000, '{id}',
                    {(mime == "image/jpeg" ? "60, 40" : "NULL, NULL")})
            """);
        using var response = await cluster.SendBodyAsync(sender, conversation, new
        {
            client_msg_id = Cluster.NewId(),
            type = mime == "image/jpeg" ? "media" : "file",
            content = new object[] { new { type = "attachment", attachment_id = id }, new { type = "text", text = "x" } },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await EventSystem.EventuallyAsync(
            async () => await cluster.CountAsync($"media.attachments WHERE id = '{id}' AND bound_at IS NOT NULL") == 1,
            "the file belongs to the message");
        return id;
    }

    /// <summary>As the worker leaves it after the processing.</summary>
    private static Task ReadyAsync(TestSystem cluster, Guid conversation, Guid file) => cluster.ExecuteAsync($$"""
        UPDATE media.attachments
           SET status = 'ready', processed_object_key = '{{file}}/image', thumbnail_object_key = '{{file}}/thumbnail',
               processed_size_bytes = 900
         WHERE id = '{{file}}';
        INSERT INTO platform.outbox_events (id, workspace_id, aggregate_type, aggregate_id, type, stream, payload)
        SELECT uuidv7(), workspace_id, 'attachment', id, 'chatcore.media.attachment.ready.v1', 'events:media',
               jsonb_build_object('attachment_id', id, 'conversation_id', conversation_id, 'message_seq', message_seq)
          FROM media.attachments WHERE id = '{{file}}' AND conversation_id = '{{conversation}}';
        NOTIFY outbox
        """);

    private static async Task SentAsync(TestSystem cluster, User sender, Guid conversation)
    {
        using var response = await cluster.SendAsync(sender, conversation, "x");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task MutedAsync(TestSystem cluster, User member, Guid conversation)
    {
        using var response = await cluster.CallAsync(
            HttpMethod.Patch, $"/v1/conversations/{conversation}/me", member, new { muted_for_seconds = 3600 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task ReportedAsync(TestSystem cluster, User reader, Guid conversation, object body)
    {
        using var response = await cluster.ReportAsync(reader, conversation, body);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    /// <summary>The list of conversations, and the messages and receipts of each, as a client reads them.</summary>
    private async Task<JsonObject> StateAsync(User reader)
    {
        using var inbox = await System.GetAsync(reader, "/v1/sync/inbox");
        var conversations = JsonNode.Parse(
            (await FLOW_F02_SendAcrossGateways.ReadAsync(inbox)).GetProperty("items").GetRawText())!.AsArray();
        var messages = new JsonObject();
        var receipts = new JsonObject();
        foreach (var conversation in conversations)
        {
            var id = (string)conversation!["id"]!;
            var history = await System.HistoryAsync(reader, Guid.Parse(id));
            messages[id] = new JsonArray([.. history.Select(message => JsonNode.Parse(message.GetRawText()))]);
            using var answer = await System.GetAsync(reader, $"/v1/conversations/{id}/receipts");
            if (answer.IsSuccessStatusCode) // Not for former members (BR-008).
            {
                receipts[id] = Ordered(JsonNode.Parse((await FLOW_F02_SendAcrossGateways.ReadAsync(answer)).GetRawText())!);
            }
        }

        return new JsonObject { ["conversations"] = conversations, ["messages"] = messages, ["receipts"] = receipts };
    }

    /// <summary>The people in the order in which they were created: the order of their IDs differs from run to run.</summary>
    private JsonNode Ordered(JsonNode receipts)
    {
        if (receipts["items"] is JsonArray items)
        {
            var known = items.ToDictionary(item => Guid.Parse((string)item!["user_id"]!));
            receipts["items"] = new JsonArray(
                [.. _people.Where(person => known.ContainsKey(person.Id)).Select(person => known[person.Id]!.DeepClone())]);
        }

        return receipts;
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

    private sealed record Scene(User Alice, User Bob, User Carol, User Dave, Guid Group, Guid OldGroup, Guid? LargeGroup, Guid? File);
}
