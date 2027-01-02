using System.Net;
using System.Text.Json;
using Amazon.S3;
using ChatCore.Media.Application;
using ChatCore.Media.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatCore.IntegrationTests;

/// <summary>Api, two gateways, a worker and the storage, for the tests about files in messages.</summary>
public sealed class FileSystemOfTests(PostgreSqlFixture postgreSql, ObjectStorageFixture storage) : IAsyncLifetime
{
    private readonly ValkeyServer _valkey = new();

    public TestSystem System { get; private set; } = null!;

    internal Uploads Uploads { get; private set; } = null!;

    public ObjectStorageFixture Storage => storage;

    public (string Key, string Value)[] Settings =>
        [("ObjectStorage:Endpoint", storage.Endpoint), ("Public:FilesUrl", storage.Endpoint)];

    public RoleHost Worker { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await storage.StartedAsync();
        await _valkey.InitializeAsync();
        System = new TestSystem(postgreSql, _valkey);
        await System.InitializeAsync();
        Uploads = new Uploads(System, System.Start("api", Settings));
        Worker = System.Start("worker", Settings);
    }

    public async ValueTask DisposeAsync()
    {
        await System.DisposeAsync();
        await _valkey.DisposeAsync();
    }

    public async Task<string?> ColumnAsync(Guid id, string column) =>
        await System.QueryAsync<string>($"SELECT coalesce({column}::text, '') FROM media.attachments WHERE id = '{id}'")
            is { Length: > 0 } value ? value : null;

    public Task WaitForAsync(Guid id, string column, string? value) => EventSystem.EventuallyAsync(
        async () => await ColumnAsync(id, column) == value, $"{column} is {value}", seconds: 30);

    internal async Task<Guid> ReadyAsync(User user, byte[] file, string mime, string purpose = "message", string name = "x")
    {
        var id = (await Uploads.UploadAsync(user, file, mime, purpose, name)).GetProperty("id").GetGuid();
        await WaitForAsync(id, "status", "ready");
        return id;
    }

    public async Task<bool> ExistsAsync(string bucket, string key)
    {
        using var client = storage.Connect(ObjectStorageFixture.Reader);
        try
        {
            await client.GetObjectMetadataAsync(bucket, key, TestContext.Current.CancellationToken);
            return true;
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode is HttpStatusCode.NotFound)
        {
            return false;
        }
    }
}

/// <summary>
/// FR-043, FR-044, INV-30, INV-31, RV-008: a file in a message, from sending it to whoever may have it, and what happens with
/// those that nobody needs (flow F09).
/// </summary>
public sealed class AT_FR044_Attachments(FileSystemOfTests files) : IClassFixture<FileSystemOfTests>
{
    private static readonly HttpClient _browser = new();
    private static readonly byte[] _pdf = "%PDF-1.7 a document"u8.ToArray();

    private TestSystem System => files.System;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static object Body(Guid attachment, string type = "media", string? caption = null, Guid? id = null)
    {
        var file = new { type = "attachment", attachment_id = attachment };
        return new
        {
            client_msg_id = id ?? Cluster.NewId(),
            type,
            content = caption is null ? new object[] { file } : [file, new { type = "text", text = caption }],
        };
    }

    private async Task<JsonElement> SentAsync(User sender, Guid conversation, object body)
    {
        using var response = await System.SendBodyAsync(sender, conversation, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private async Task<JsonElement> LinksAsync(User user, params object[] items)
    {
        using var response = await System.CallAsync(
            HttpMethod.Post, "/v1/attachments/links", user, new { items }, api: files.Uploads.Api);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items");
    }

    private async Task<HttpStatusCode> ReadAsync(User user, Guid attachment, string path = "")
    {
        using var response = await System.CallAsync(
            HttpMethod.Get, $"/v1/attachments/{attachment}{path}", user, api: files.Uploads.Api);
        return response.StatusCode;
    }

    private async Task AssertReadableAsync(User user, Guid attachment, bool isReadable)
    {
        Assert.Equal(isReadable ? HttpStatusCode.OK : HttpStatusCode.NotFound, await ReadAsync(user, attachment));
        var links = await LinksAsync(user, new { attachment_id = attachment });
        Assert.Equal(isReadable ? 1 : 0, links.GetArrayLength());
        // Never 403, which would say that there is something.
        Assert.Equal(isReadable, await ReadAsync(user, attachment, "/download") != HttpStatusCode.NotFound);
    }

    private async Task<JsonElement> MessageAsync(User reader, Guid conversation, long seq)
    {
        using var response = await System.GetAsync(reader, $"/v1/conversations/{conversation}/messages?after_seq={seq - 1}&limit=1");
        return (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("items")[0];
    }

    [Fact]
    public async Task Picture_arrives_at_once_and_everybody_learns_once_that_it_is_ready()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);
        var uploaded = await files.Uploads.UploadAsync(alice, Pictures.WithMetadata(), "image/jpeg", name: "Đà Lạt.jpg");
        var id = uploaded.GetProperty("id").GetGuid();

        var sent = await SentAsync(alice, conversation, Body(id, caption: "Tối nay?"));

        Assert.Equal("[Photo] Tối nay?", sent.GetProperty("fallback").GetString());
        var arrived = (await ofBob.ReceiveAsync()).GetProperty("data").GetProperty("message");
        var info = Assert.Single(arrived.GetProperty("attachments").EnumerateArray());
        Assert.Equal((60, 40), (info.GetProperty("width").GetInt32(), info.GetProperty("height").GetInt32()));
        Assert.Equal("Đà Lạt.jpg", info.GetProperty("name").GetString());
        Assert.False(arrived.GetProperty("content")[0].TryGetProperty("info", out _));
        if (info.GetProperty("status").GetString() != "ready")
        {
            var updated = await ofBob.ReceiveAsync(TimeSpan.FromSeconds(30)); // A picture takes longer on a busy machine.
            Assert.Equal("message.updated", updated.GetProperty("type").GetString());
            var data = updated.GetProperty("data");
            Assert.Equal("attachments", data.GetProperty("change").GetString());
            Assert.Equal(1, data.GetProperty("mod_seq").GetInt64());
            Assert.Equal("ready", data.GetProperty("message").GetProperty("attachments")[0].GetProperty("status").GetString());
        }

        await files.WaitForAsync(id, "message_seq", "1");
        await Task.Delay(1_000, Token);
        Assert.Empty(await ofBob.DrainAsync()); // Once.
        var stored = await MessageAsync(bob, conversation, 1);
        Assert.Equal("ready", stored.GetProperty("attachments")[0].GetProperty("status").GetString());

        var links = await LinksAsync(
            bob, new { attachment_id = id, variant = "thumbnail" }, new { attachment_id = id }, new { attachment_id = id, download = true });
        foreach (var (link, mime, disposition) in new[]
            { (links[0], "image/webp", "inline"), (links[1], "image/jpeg", "inline"), (links[2], "image/jpeg", "attachment") })
        {
            using var file = await _browser.GetAsync(new Uri(link.GetProperty("url").GetString()!), Token);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal(mime, file.Content.Headers.ContentType?.ToString());
            Assert.Equal(disposition, file.Content.Headers.ContentDisposition?.DispositionType);
            var content = await file.Content.ReadAsByteArrayAsync(Token);
            Assert.True(content.AsSpan().IndexOf("Secret"u8) < 0);
            Assert.InRange(
                link.GetProperty("expires_at").GetDateTimeOffset() - TimeProvider.System.GetUtcNow(),
                TimeSpan.FromMinutes(4),
                TimeSpan.FromMinutes(5));
        }

        // The client of the tests follows the redirect to the storage, as a program does that has the token.
        Assert.Equal(HttpStatusCode.OK, await ReadAsync(bob, id, "/download?variant=thumbnail"));
        Assert.Equal(HttpStatusCode.BadRequest, await ReadAsync(bob, id, "/download?variant=large"));
    }

    [Fact]
    public async Task Picture_that_was_ready_before_it_was_sent_needs_no_second_frame()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var id = await files.ReadyAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg");
        await using var ofBob = await RealtimeClient.ConnectAsync(System.Gateway1, bob);

        await SentAsync(alice, conversation, Body(id));

        var arrived = (await ofBob.ReceiveAsync()).GetProperty("data").GetProperty("message");
        Assert.Equal("ready", arrived.GetProperty("attachments")[0].GetProperty("status").GetString());
        await AssertReadableAsync(bob, id, true); // Also in the moment before it is attached.
        await files.WaitForAsync(id, "message_seq", "1");
        await Task.Delay(500, Token);
        Assert.Empty(await ofBob.DrainAsync());
    }

    [Fact]
    public async Task Picture_that_is_refused_after_it_was_sent_says_so_in_the_message()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var id = (await files.Uploads.UploadAsync(alice, Pictures.Bomb(), "image/png")).GetProperty("id").GetGuid();
        using var response = await System.SendBodyAsync(alice, conversation, Body(id));
        if (!response.IsSuccessStatusCode)
        {
            return; // The processing was faster than the request; the next test has that case.
        }

        await EventSystem.EventuallyAsync(
            async () => (await MessageAsync(bob, conversation, 1)).GetProperty("attachments")[0].GetProperty("status").GetString() == "rejected",
            "the message says that the file was refused");
        Assert.Equal(HttpStatusCode.Conflict, await ReadAsync(bob, id, "/download"));
        Assert.Equal(JsonValueKind.Null, (await LinksAsync(bob, new { attachment_id = id }))[0].GetProperty("url").ValueKind);
    }

    [Fact]
    public async Task File_that_cannot_be_sent_is_refused_before_the_message_is_stored()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var ready = await files.ReadyAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg");
        var document = await files.ReadyAsync(alice, _pdf, "application/pdf");
        var ofBob = await files.ReadyAsync(bob, _pdf, "application/pdf");
        var avatar = await files.ReadyAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg", "avatar");
        var deleted = await files.ReadyAsync(alice, _pdf, "application/pdf");
        await System.ExecuteAsync($"UPDATE media.attachments SET status = 'deleted' WHERE id = '{deleted}'");
        var old = await files.ReadyAsync(alice, _pdf, "application/pdf");
        await System.ExecuteAsync($"UPDATE media.attachments SET created_at = now() - interval '23 hours 1 minute' WHERE id = '{old}'");
        var refused = (await files.Uploads.UploadAsync(alice, Pictures.Bomb(), "image/png")).GetProperty("id").GetGuid();
        await files.WaitForAsync(refused, "status", "rejected");
        using var created = await System.CallAsync(
            HttpMethod.Post, "/v1/attachments", alice, new { name = "x", size_bytes = 5, mime = "text/plain", purpose = "message" }, api: files.Uploads.Api);
        var pending = (await FLOW_F02_SendAcrossGateways.ReadAsync(created)).GetProperty("attachment").GetProperty("id").GetGuid();

        const string Id = "/content/0/attachment_id";
        await RefusedAsync(Body(ofBob, "file"), Id, "not_found");
        await RefusedAsync(Body(Cluster.NewId(), "file"), Id, "not_found");
        await RefusedAsync(Body(avatar), Id, "not_found");
        await RefusedAsync(Body(deleted, "file"), Id, "not_found");
        await RefusedAsync(Body(old, "file"), Id, "not_found"); // It may be cleaned up at any moment.
        await RefusedAsync(Body(pending, "file"), Id, "not_uploaded");
        await RefusedAsync(Body(refused), Id, "rejected");
        await RefusedAsync(Body(ready, "file"), "/type", "wrong_type");
        await RefusedAsync(Body(document), "/type", "wrong_type");
        await RefusedAsync(
            Content("media", new { type = "attachment", attachment_id = ready }, new { type = "attachment", attachment_id = ready }),
            "/content/1",
            "too_many_attachments");
        await RefusedAsync(Content("media", new { type = "text", text = "x" }), "/content", "required");
        await RefusedAsync(
            Content("media", new { type = "attachment", attachment_id = ready }, new { type = "text", text = "" }), "/content/1/text", "required");
        await RefusedAsync(Content("media", new { type = "attachment", attachment_id = "x" }), Id, "invalid_format");
        await RefusedAsync(Content("text", new { type = "attachment", attachment_id = ready }), "/content/0/type", "unsupported_type");
        Assert.Equal(0, await System.LastSeqAsync(conversation));

        // The order of the blocks does not matter, and a second attempt gets the first message.
        var again = Cluster.NewId();
        var body = new
        {
            client_msg_id = again,
            type = "media",
            content = new object[] { new { type = "text", text = "c" }, new { type = "attachment", attachment_id = ready } },
        };
        var first = await SentAsync(alice, conversation, body);
        Assert.Equal("attachment", first.GetProperty("content")[0].GetProperty("type").GetString());
        await files.WaitForAsync(ready, "message_seq", "1");
        using var repeated = await System.SendBodyAsync(alice, conversation, body);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        await RefusedAsync(Body(ready), Id, "already_used");

        static object Content(string type, params object[] content) => new { client_msg_id = Cluster.NewId(), type, content };

        async Task RefusedAsync(object body, string field, string code)
        {
            using var response = await System.SendContentAsync(
                alice, conversation, new StringContent(JsonSerializer.Serialize(body), new global::System.Net.Http.Headers.MediaTypeHeaderValue("application/json")));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
            Assert.Equal((field, code), (error.GetProperty("pointer").GetString(), error.GetProperty("code").GetString()));
        }
    }

    [Fact]
    public async Task INV30_of_two_messages_with_the_same_file_one_has_it()
    {
        for (var round = 0; round < 5; round++)
        {
            var (alice, bob) = (User.Create(), User.Create());
            var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
            var id = await files.ReadyAsync(alice, _pdf, "application/pdf");

            var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => System.SendBodyAsync(alice, conversation, Body(id, "file"))));

            var stored = answers.Count(answer => answer.StatusCode == HttpStatusCode.Created);
            Assert.InRange(stored, 1, 3);
            await EventSystem.EventuallyAsync(
                async () =>
                {
                    var states = new List<string>();
                    for (var seq = 1; seq <= stored; seq++)
                    {
                        states.Add((await MessageAsync(bob, conversation, seq)).GetProperty("attachments")[0].GetProperty("status").GetString()!);
                    }

                    return states.Count(state => state == "ready") == 1 && states.Count(state => state == "deleted") == stored - 1;
                },
                "one message has the file and the others say that it is not there");
            foreach (var answer in answers)
            {
                answer.Dispose();
            }
        }
    }

    [Fact]
    public async Task INV30_the_first_message_has_the_file_also_when_its_event_comes_last()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var id = await files.ReadyAsync(alice, _pdf, "application/pdf");
        JsonElement first = default, second = default;
        await WithoutEventsAsync(async () =>
        {
            first = await SentAsync(alice, conversation, Body(id, "file"));
            second = await SentAsync(alice, conversation, Body(id, "file"));
        });

        await BindAsync(alice, second, id, "ready");
        await BindAsync(alice, first, id, "ready");

        Assert.Equal("1", await files.ColumnAsync(id, "message_seq"));
        await EventSystem.EventuallyAsync(() => HasStatusAsync(bob, conversation, 2, "deleted"), "the second message says that the file is not there");
        Assert.True(await HasStatusAsync(bob, conversation, 1, "ready"));
    }

    [Fact]
    public async Task RV008_a_result_from_before_the_file_belonged_to_the_message_is_not_lost()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var id = await files.ReadyAsync(alice, _pdf, "application/pdf");
        JsonElement sent = default;
        // As if the processing had ended after the message was stored, and before anybody knew that they belong together.
        await System.ExecuteAsync($"UPDATE media.attachments SET status = 'uploaded' WHERE id = '{id}'");
        await WithoutEventsAsync(async () => sent = await SentAsync(alice, conversation, Body(id, "file")));
        await System.ExecuteAsync($"UPDATE media.attachments SET status = 'ready' WHERE id = '{id}'");
        Assert.True(await HasStatusAsync(bob, conversation, 1, "uploaded"));

        await BindAsync(alice, sent, id, "uploaded");

        await EventSystem.EventuallyAsync(() => HasStatusAsync(bob, conversation, 1, "ready"), "the message says that the file is ready");
    }

    private async Task<bool> HasStatusAsync(User user, Guid conversation, long seq, string status) =>
        (await MessageAsync(user, conversation, seq)).GetProperty("attachments")[0].GetProperty("status").GetString() == status;

    /// <summary>The events about messages that are stored meanwhile never come by themselves.</summary>
    private async Task WithoutEventsAsync(Func<Task> work)
    {
        await System.ExecuteAsync(
            $"CREATE RULE silent AS ON INSERT TO platform.outbox_events WHERE NEW.type = '{MessageCreatedV1.EventType}' DO INSTEAD NOTHING");
        try
        {
            await work();
        }
        finally
        {
            await System.ExecuteAsync("DROP RULE silent ON platform.outbox_events");
        }
    }

    private async Task BindAsync(User sender, JsonElement message, Guid file, string status)
    {
        var (conversation, seq) = (message.GetProperty("conversation_id").GetGuid(), message.GetProperty("seq").GetInt64());
        var content = JsonSerializer.SerializeToElement(new[] { new { type = "attachment", attachment_id = file, info = new { status } } });
        var id = message.GetProperty("id").GetGuid();
        await files.Worker.Services.GetRequiredService<MediaBinding>().HandleAsync(
            new CloudEvent<MessageCreatedV1>
            {
                SpecVersion = "1.0",
                Id = Cluster.NewId(),
                Source = "test",
                Type = MessageCreatedV1.EventType,
                Subject = conversation,
                Time = TimeProvider.System.GetUtcNow().UtcDateTime,
                DataContentType = "application/json",
                DataSchema = "test",
                WorkspaceId = TestSystem.WorkspaceId,
                Data = new(conversation, "direct", seq, id, sender.Id, "user", "file", content, "", [], null, 1, TimeProvider.System.GetUtcNow().UtcDateTime),
            },
            Token);
    }

    [Fact]
    public async Task INV31_only_who_can_read_the_message_gets_its_file()
    {
        var (alice, bob, carol, dave, eve) = (User.Create(), User.Create(), User.Create(), User.Create(), User.Create());
        var group = await System.CreateGroupAsync(alice, bob, carol);
        var before = await files.ReadyAsync(alice, _pdf, "application/pdf");
        await AssertReadableAsync(alice, before, true); // Nobody else before it is sent.
        await AssertReadableAsync(bob, before, false);
        var first = (await SentAsync(alice, group, Body(before, "file"))).GetProperty("seq").GetInt64();
        await System.RemovedAsync(alice, group, bob);
        await System.AddedAsync(alice, group, dave);
        var after = await files.ReadyAsync(alice, _pdf, "application/pdf");
        await SentAsync(alice, group, Body(after, "file"));
        await files.WaitForAsync(after, "bound_at IS NOT NULL", "true");

        foreach (var (user, readsBefore, readsAfter) in new[]
            { (alice, true, true), (carol, true, true), (bob, true, false), (dave, false, true), (eve, false, false) })
        {
            await AssertReadableAsync(user, before, readsBefore);
            await AssertReadableAsync(user, after, readsAfter);
        }

        // Several at once: only those that are allowed, and nothing about the others.
        var ofDave = await LinksAsync(dave, new { attachment_id = before }, new { attachment_id = after }, new { attachment_id = Cluster.NewId() });
        Assert.Equal(after, Assert.Single(ofDave.EnumerateArray()).GetProperty("attachment").GetProperty("id").GetGuid());

        // Recalled (as STORY-0311 will do it): nobody any more, not even its author.
        await System.ExecuteAsync(
            $"UPDATE messaging.messages SET content = NULL, deleted_at = now() WHERE conversation_id = '{group}' AND seq = {first}");
        await AssertReadableAsync(carol, before, false);
        await AssertReadableAsync(alice, before, false);
        // Archived: nobody has access (BR-007).
        await System.ExecuteAsync($"UPDATE messaging.conversations SET status = 'archived' WHERE id = '{group}'");
        await AssertReadableAsync(carol, after, false);
        using var anonymous = await System.CallAsync(HttpMethod.Get, $"/v1/attachments/{after}", null, api: files.Uploads.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task INV31_everybody_who_finds_a_person_sees_their_current_picture_and_no_earlier_one()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var first = await files.ReadyAsync(alice, Pictures.Of(300, 200, ".jpg"), "image/jpeg", "avatar");
        await AssertReadableAsync(bob, first, false); // Not chosen yet.
        await ChooseAsync(first);
        await AssertReadableAsync(bob, first, true);
        await files.WaitForAsync(first, "bound_at IS NOT NULL", "true");

        var second = await files.ReadyAsync(alice, Pictures.Of(200, 300, ".jpg"), "image/jpeg", "avatar");
        await ChooseAsync(second);
        await AssertReadableAsync(bob, first, false);
        await AssertReadableAsync(bob, second, true);
        await files.WaitForAsync(first, "bound_at IS NOT NULL", "false");
        await files.WaitForAsync(second, "bound_at IS NOT NULL", "true");

        await ChooseAsync(null);
        await AssertReadableAsync(bob, second, false);

        async Task ChooseAsync(Guid? picture)
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(new { avatar_attachment_id = picture }),
                new global::System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json"));
            using var request = new HttpRequestMessage(HttpMethod.Patch, "/v1/me") { Content = content };
            request.Headers.Authorization = new("Bearer", alice.Token);
            using var response = await files.Uploads.Api.Client.SendAsync(request, Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("báo cáo \"cuối\" năm; 100%.pdf")]
    [InlineData("تقرير نهائي.pdf")]
    [InlineData("a/b\\c 'd'.pdf")]
    [InlineData("👨‍👩‍👧 x 255")]
    public async Task Name_of_a_file_survives_whatever_people_write(string name)
    {
        if (name.EndsWith("255", StringComparison.Ordinal))
        {
            name = string.Concat(Enumerable.Repeat("👋", 251)) + ".pdf";
        }

        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var id = await files.ReadyAsync(alice, _pdf, "application/pdf", name: name);
        var sent = await SentAsync(alice, conversation, Body(id, "file"));
        Assert.Equal($"[File] {name}", sent.GetProperty("fallback").GetString());

        var url = (await LinksAsync(bob, new { attachment_id = id }))[0].GetProperty("url").GetString()!;
        using var file = await _browser.GetAsync(new Uri(url), Token);

        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/octet-stream", file.Content.Headers.ContentType?.ToString());
        Assert.Equal("attachment", file.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(name, file.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal(_pdf, await file.Content.ReadAsByteArrayAsync(Token));
    }

    /// <summary>RV-008: the event of the message is late, and the cleanup comes first.</summary>
    [Fact]
    public async Task Cleanup_deletes_what_belongs_to_nothing_and_nothing_else()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var conversation = await System.CreateConversationAsync(alice.Id, bob.Id);
        var unused = await files.ReadyAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg");
        var young = await files.ReadyAsync(alice, _pdf, "application/pdf");
        var avatar = await files.ReadyAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg", "avatar");
        var sent = await files.ReadyAsync(alice, _pdf, "application/pdf");
        using var created = await System.CallAsync(
            HttpMethod.Post, "/v1/attachments", alice, new { name = "x", size_bytes = 5, mime = "text/plain", purpose = "message" }, api: files.Uploads.Api);
        var answer = await FLOW_F02_SendAcrossGateways.ReadAsync(created);
        var pending = answer.GetProperty("attachment").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, await Uploads.SendAsync(answer.GetProperty("upload"), "never"u8.ToArray()));
        // Their events never come.
        await System.ExecuteAsync("CREATE RULE silent AS ON INSERT TO platform.outbox_events DO INSTEAD NOTHING");
        try
        {
            await SentAsync(alice, conversation, Body(sent, "file"));
            await System.ExecuteAsync($"UPDATE identity.users SET avatar_attachment_id = '{avatar}' WHERE id = '{alice.Id}'");
        }
        finally
        {
            await System.ExecuteAsync("DROP RULE silent ON platform.outbox_events");
        }

        var incoming = (await files.ColumnAsync(pending, "object_key"))!;
        Assert.True(await files.ExistsAsync("uploads", incoming));
        await System.ExecuteAsync(
            $"UPDATE media.attachments SET created_at = now() - interval '25 hours' WHERE id IN ('{unused}', '{avatar}', '{sent}', '{pending}')");

        var cleanup = files.Worker.Services.GetRequiredService<UnattachedCleanup>();
        await cleanup.RunAsync(Token);
        Assert.Equal(0, await cleanup.RunAsync(Token)); // Nothing is looked at twice.

        foreach (var (id, status) in new[]
            { (unused, "deleted"), (pending, "deleted"), (young, "ready"), (avatar, "ready"), (sent, "ready") })
        {
            Assert.Equal(status, await files.ColumnAsync(id, "status"));
        }

        Assert.Equal("1", await files.ColumnAsync(sent, "message_seq"));
        await AssertReadableAsync(bob, sent, true);
        Assert.Null(await files.ColumnAsync(unused, "original_name"));
        await files.WaitForAsync(unused, "copies_deleted_at IS NOT NULL", "true");
        await files.WaitForAsync(pending, "original_deleted_at IS NOT NULL", "true");
        Assert.False(await files.ExistsAsync("media", ObjectKeys.Processed(TestSystem.WorkspaceId, unused)));
        Assert.False(await files.ExistsAsync("media", ObjectKeys.Thumbnail(TestSystem.WorkspaceId, unused)));
        Assert.False(await files.ExistsAsync("uploads", incoming));
    }

    [Fact]
    public async Task Objects_that_no_record_names_go_after_two_days()
    {
        var alice = User.Create();
        var kept = await files.ReadyAsync(alice, _pdf, "application/pdf");
        var key = (await files.ColumnAsync(kept, "object_key"))!;
        var orphans = new[] { $"incoming/{TestSystem.WorkspaceId}/{Cluster.NewId():N}", $"{TestSystem.WorkspaceId}/{Cluster.NewId():N}" };
        using (var client = files.Storage.Connect(ObjectStorageFixture.Api))
        {
            foreach (var orphan in orphans)
            {
                await client.PutObjectAsync(new() { BucketName = "uploads", Key = orphan, ContentBody = "x" }, Token);
            }
        }

        // All test classes share the storage, and each has its own database: for this one the files of the others are orphans.
        var ofOthers = $"incoming/{TestSystem.WorkspaceId}/{Cluster.NewId():N}";
        using (var client = files.Storage.Connect(ObjectStorageFixture.Api))
        {
            await client.PutObjectAsync(new() { BucketName = "uploads", Key = ofOthers, ContentBody = "x" }, Token);
        }

        var clock = new MovedClock();
        var api = System.Start(
            "api",
            services =>
            {
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(clock));
                services.Decorate<IObjectStorage>(inner => new OnlyThese(inner, [.. orphans, key]));
            },
            files.Settings);
        var sweep = api.Services.GetRequiredService<OrphanSweep>();
        await sweep.RunAsync(Token);
        Assert.True(await files.ExistsAsync("uploads", orphans[0]));

        clock.Move(TimeSpan.FromHours(49).TotalSeconds);
        await sweep.RunAsync(Token);

        foreach (var orphan in orphans)
        {
            Assert.False(await files.ExistsAsync("uploads", orphan));
        }

        Assert.True(await files.ExistsAsync("uploads", key));
        Assert.True(await files.ExistsAsync("uploads", ofOthers));
    }

    [Fact]
    public async Task Requests_for_links_are_checked_limited_and_can_be_switched_off()
    {
        var alice = User.Create();
        var limited = System.Start("api", [.. files.Settings, ("RateLimits:FileLinksPerUser:Permits", "1")]);
        var off = System.Start("api", [.. files.Settings, ("Features:media.downloads", "false"), ("Features:messaging.attachments", "false")]);
        var item = new { attachment_id = Cluster.NewId() };

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(limited, new { items = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(limited, new { items = Enumerable.Repeat(item, 51) }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(limited, new { items = new object?[] { null } }));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(limited, new { items = new[] { item } }));
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusAsync(limited, new { items = new[] { item } }));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(off, new { items = new[] { item } }));
        var conversation = await System.CreateConversationAsync(alice.Id);
        var id = await files.ReadyAsync(alice, _pdf, "application/pdf");
        using var refused = await System.SendContentAsync(
            alice, conversation, global::System.Net.Http.Json.JsonContent.Create(Body(id, "file")), off);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        async Task<HttpStatusCode> StatusAsync(RoleHost api, object body)
        {
            using var response = await System.CallAsync(HttpMethod.Post, "/v1/attachments/links", alice, body, api: api);
            return response.StatusCode;
        }
    }
}

/// <summary>The storage, as if nothing else were in it.</summary>
internal sealed class OnlyThese(IObjectStorage inner, string[] keys) : IObjectStorage
{
    public async Task<(IReadOnlyList<StoredObject> Objects, string? Next)> ListAsync(
        string? next, CancellationToken cancellationToken)
    {
        var (objects, following) = await inner.ListAsync(next, cancellationToken);
        return ([.. objects.Where(each => keys.Contains(each.Key))], following);
    }

    public UploadForm CreateUploadForm(string key, long sizeBytes, DateTimeOffset expiresAt) =>
        inner.CreateUploadForm(key, sizeBytes, expiresAt);

    public Task<long?> CopyAsync(string key, string newKey, CancellationToken cancellationToken) =>
        inner.CopyAsync(key, newKey, cancellationToken);

    public Task<byte[]> ReadAsync(string key, long offset, int length, CancellationToken cancellationToken) =>
        inner.ReadAsync(key, offset, length, cancellationToken);

    public string CreateDownloadLink(StoredFile file, DateTimeOffset expiresAt) => inner.CreateDownloadLink(file, expiresAt);

    public Task DeleteAsync(string key, CancellationToken cancellationToken) => inner.DeleteAsync(key, cancellationToken);
}
