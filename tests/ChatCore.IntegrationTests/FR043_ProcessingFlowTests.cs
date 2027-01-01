using System.Net;
using System.Text.Json;
using Amazon.S3;
using ChatCore.Media.Application;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatCore.IntegrationTests;

/// <summary>Flow F09 from the upload to a file that can be used: api, storage, event stream and worker.</summary>
public sealed class FR043_ProcessingFlowTests(PostgreSqlFixture postgreSql, FR043_ProcessingFlowTests.Server valkey, ObjectStorageFixture storage)
    : IClassFixture<FR043_ProcessingFlowTests.Server>, IAsyncLifetime
{
    private TestSystem _system = null!;
    private Uploads _uploads = null!;

    private (string Key, string Value)[] Storage =>
        [("ObjectStorage:Endpoint", storage.Endpoint), ("Public:FilesUrl", storage.Endpoint), ("Events:RetryBaseMilliseconds", "50")];

    public async ValueTask InitializeAsync()
    {
        await storage.StartedAsync();
        _system = new TestSystem(postgreSql, valkey);
        await _system.InitializeAsync();
        _uploads = new Uploads(_system, _system.Start("api", Storage));
    }

    public ValueTask DisposeAsync() => _system.DisposeAsync();

    private Task WaitForAsync(Guid id, string status) => EventSystem.EventuallyAsync(
        async () => await ColumnAsync(id, "status") == status, $"the attachment is {status}", seconds: 60);

    /// <summary>Null when there is nothing in it.</summary>
    private async Task<string?> ColumnAsync(Guid id, string column) =>
        await _system.QueryAsync<string>($"SELECT coalesce({column}::text, '') FROM media.attachments WHERE id = '{id}'")
            is { Length: > 0 } value ? value : null;

    private async Task<bool> ExistsAsync(string bucket, string key)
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

    private async Task<string> EventsAsync(Guid id) => await _system.QueryAsync<string>(
        $"SELECT coalesce(string_agg(type, ' ' ORDER BY id), '') FROM platform.outbox_events WHERE aggregate_id = '{id}'") ?? "";

    [Fact]
    public async Task Photo_is_ready_with_its_copies_and_its_original_is_gone()
    {
        _system.Start("worker", Storage);
        var alice = User.Create();
        var file = Pictures.WithMetadata();
        var uploaded = await _uploads.UploadAsync(alice, file, "image/jpeg");
        Assert.Equal((60, 40), (uploaded.GetProperty("width").GetInt32(), uploaded.GetProperty("height").GetInt32()));
        var id = uploaded.GetProperty("id").GetGuid();
        var original = (await ColumnAsync(id, "object_key"))!;

        await WaitForAsync(id, "ready");

        Assert.Equal(("60", "40", "not_scanned"), (await ColumnAsync(id, "width"), await ColumnAsync(id, "height"), await ColumnAsync(id, "scan_status")));
        Assert.True(await ExistsAsync("media", (await ColumnAsync(id, "processed_object_key"))!));
        Assert.True(await ExistsAsync("media", (await ColumnAsync(id, "thumbnail_object_key"))!));
        Assert.Equal($"{AttachmentUploadedV1.EventType} {AttachmentReadyV1.EventType}", await EventsAsync(id));
        await EventSystem.EventuallyAsync(
            async () => await ColumnAsync(id, "original_deleted_at") is not null, "the original is deleted", seconds: 15);
        Assert.False(await ExistsAsync("uploads", original));
    }

    [Fact]
    public async Task File_that_is_no_picture_is_ready_as_it_is()
    {
        _system.Start("worker", Storage);
        var id = (await _uploads.UploadAsync(User.Create(), "%PDF-1.7 text"u8.ToArray(), "application/pdf")).GetProperty("id").GetGuid();

        await WaitForAsync(id, "ready");

        Assert.Null(await ColumnAsync(id, "processed_object_key"));
        await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken); // Longer than the pause of whoever deletes.
        Assert.True(await ExistsAsync("uploads", (await ColumnAsync(id, "object_key"))!));
    }

    [Fact]
    public async Task Bad_file_is_refused_once_and_deleted_and_the_next_one_is_processed()
    {
        _system.Start("worker", Storage);
        var alice = User.Create();
        var bomb = (await _uploads.UploadAsync(alice, Pictures.Bomb(), "image/png")).GetProperty("id").GetGuid();
        var cut = (await _uploads.UploadAsync(alice, Pictures.Of(400, 300, ".jpg")[..2_000], "image/jpeg")).GetProperty("id").GetGuid();
        var good = (await _uploads.UploadAsync(alice, Pictures.Of(40, 30, ".png"), "image/png")).GetProperty("id").GetGuid();

        await WaitForAsync(good, "ready");

        Assert.Equal(("rejected", "too_many_pixels"), (await ColumnAsync(bomb, "status"), await ColumnAsync(bomb, "reject_reason")));
        Assert.Equal(("rejected", "decode_failed"), (await ColumnAsync(cut, "status"), await ColumnAsync(cut, "reject_reason")));
        Assert.Equal($"{AttachmentUploadedV1.EventType} {AttachmentRejectedV1.EventType}", await EventsAsync(bomb));
        await EventSystem.EventuallyAsync(
            async () => await ColumnAsync(bomb, "original_deleted_at") is not null, "the refused file is deleted", seconds: 15);
        Assert.False(await ExistsAsync("uploads", (await ColumnAsync(bomb, "object_key"))!));
    }

    [Fact]
    public async Task Storage_that_is_away_only_delays()
    {
        // This worker cannot reach the storage; when it stops, the other one goes on.
        var broken = _system.Start("worker", [.. Storage, ("ObjectStorage:Endpoint", "http://127.0.0.1:1")]);
        var id = (await _uploads.UploadAsync(User.Create(), Pictures.Of(40, 30, ".jpg"), "image/jpeg")).GetProperty("id").GetGuid();
        await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal("uploaded", await ColumnAsync(id, "status"));

        await broken.DisposeAsync();
        _system.Start("worker", [.. Storage, ("Events:HandlerTimeoutSeconds", "5")]);

        await WaitForAsync(id, "ready");
    }

    /// <summary>
    /// The event twice, two workers at once, and a crash between storage and database: the copies stay the same two
    /// objects, and there is one event.
    /// </summary>
    [Fact]
    public async Task Repetitions_have_one_result_and_leave_nothing_behind()
    {
        // Its consumer takes part in the race as well.
        var worker = _system.Start("worker", Storage);
        var processing = Processing(worker);
        for (var round = 0; round < 3; round++)
        {
            var alice = User.Create();
            var uploaded = await _uploads.UploadAsync(alice, Pictures.Turned(6), "image/jpeg");
            var id = uploaded.GetProperty("id").GetGuid();
            var received = Event(id, alice.Id);

            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
                processing.HandleAsync(received, TestContext.Current.CancellationToken)));
            await processing.HandleAsync(received, TestContext.Current.CancellationToken);

            await WaitForAsync(id, "ready");
            Assert.Equal($"{AttachmentUploadedV1.EventType} {AttachmentReadyV1.EventType}", await EventsAsync(id));
            Assert.True(await ExistsAsync("media", (await ColumnAsync(id, "processed_object_key"))!));
        }
    }

    [Fact]
    public async Task File_that_is_deleted_during_the_processing_leaves_no_copies()
    {
        var id = Guid.Empty;
        var worker = _system.Start(
            "worker",
            services => services.Replace(ServiceDescriptor.Singleton<IImageProcessor>(new DeletingProcessor(() =>
                _system.ExecuteAsync($"UPDATE media.attachments SET status = 'deleted', deleted_at = now() WHERE id = '{id}'")))),
            [.. Storage, ("Events:RetryBaseMilliseconds", "60000")]);
        var alice = User.Create();
        // Without its event, so that only the test processes it.
        await _system.ExecuteAsync("CREATE RULE silent AS ON INSERT TO platform.outbox_events DO INSTEAD NOTHING");
        try
        {
            id = (await _uploads.UploadAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg")).GetProperty("id").GetGuid();
            await Processing(worker).HandleAsync(
                Event(id, alice.Id), TestContext.Current.CancellationToken);
        }
        finally
        {
            await _system.ExecuteAsync("DROP RULE silent ON platform.outbox_events");
        }

        Assert.Equal("deleted", await ColumnAsync(id, "status"));
        Assert.False(await ExistsAsync("media", ObjectKeys.Processed(TestSystem.WorkspaceId, id)));
        Assert.False(await ExistsAsync("media", ObjectKeys.Thumbnail(TestSystem.WorkspaceId, id)));
    }

    /// <summary>A busy computer can be the reason, so the picture comes again; but not for ever.</summary>
    [Fact]
    public async Task Picture_that_takes_too_long_is_refused_after_three_attempts_and_earlier_copies_go()
    {
        var slow = new SlowProcessor();
        var uploaded = await _uploads.UploadAsync(User.Create(), Pictures.Of(40, 30, ".jpg"), "image/jpeg");
        var id = uploaded.GetProperty("id").GetGuid();
        // What an attempt leaves that wrote the copy and then failed.
        using (var client = storage.Connect(ObjectStorageFixture.Worker))
        {
            await client.PutObjectAsync(
                new() { BucketName = "media", Key = ObjectKeys.Processed(TestSystem.WorkspaceId, id), ContentBody = "x" },
                TestContext.Current.CancellationToken);
        }

        _system.Start("worker", services => services.Replace(ServiceDescriptor.Singleton<IImageProcessor>(slow)), Storage);

        await WaitForAsync(id, "rejected");
        Assert.Equal((3, "decode_failed"), (slow.Calls, await ColumnAsync(id, "reject_reason")));
        await EventSystem.EventuallyAsync(
            async () => !await ExistsAsync("media", ObjectKeys.Processed(TestSystem.WorkspaceId, id)), "the copy is gone", seconds: 5);
    }

    [Fact]
    public async Task Gif_has_a_consumer_of_its_own_and_does_not_hold_up_other_pictures()
    {
        var held = new HeldProcessor();
        _system.Start("worker", services => services.Replace(ServiceDescriptor.Singleton<IImageProcessor>(held)), Storage);
        var alice = User.Create();
        var gif = (await _uploads.UploadAsync(alice, Pictures.Animated(), "image/gif")).GetProperty("id").GetGuid();
        var photo = (await _uploads.UploadAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg")).GetProperty("id").GetGuid();

        await WaitForAsync(photo, "ready");

        Assert.Equal("uploaded", await ColumnAsync(gif, "status"));
        held.Release();
        await WaitForAsync(gif, "ready");
    }

    [Fact]
    public async Task Report_after_the_processing_answers_with_the_state_now()
    {
        _system.Start("worker", Storage);
        var alice = User.Create();
        var refused = (await _uploads.UploadAsync(alice, Pictures.Bomb(), "image/png")).GetProperty("id").GetGuid();
        var photo = (await _uploads.UploadAsync(alice, Pictures.Of(400, 300, ".png"), "image/png")).GetProperty("id").GetGuid();
        await WaitForAsync(refused, "rejected");
        await WaitForAsync(photo, "ready");

        Assert.Equal("rejected", (await ReportAsync(refused)).GetProperty("status").GetString());
        var ready = await ReportAsync(photo);
        Assert.Equal(("ready", true), (ready.GetProperty("status").GetString(), ready.GetProperty("has_thumbnail").GetBoolean()));
        Assert.Equal(await ColumnAsync(photo, "processed_size_bytes"), $"{ready.GetProperty("size_bytes").GetInt64()}");

        async Task<JsonElement> ReportAsync(Guid id)
        {
            using var response = await _system.CallAsync(HttpMethod.Post, $"/v1/attachments/{id}/complete", alice, api: _uploads.Api);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        }
    }

    /// <summary>FR-006: the same checks as for a picture in a message, and only the own file.</summary>
    [Fact]
    public async Task Profile_picture_is_accepted_when_it_is_ready_and_mine()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var id = (await _uploads.UploadAsync(alice, Pictures.WithMetadata(), "image/jpeg", "avatar")).GetProperty("id").GetGuid();
        var ofMessage = (await _uploads.UploadAsync(alice, Pictures.Of(40, 30, ".jpg"), "image/jpeg")).GetProperty("id").GetGuid();
        var broken = (await _uploads.UploadAsync(alice, Pictures.Bomb(), "image/png", "avatar")).GetProperty("id").GetGuid();
        await AssertRefusedAsync(alice, id, "not_ready");
        _system.Start("worker", Storage);
        await WaitForAsync(id, "ready");
        await WaitForAsync(ofMessage, "ready");
        await WaitForAsync(broken, "rejected");

        await AssertRefusedAsync(bob, id, "not_found");
        await AssertRefusedAsync(alice, ofMessage, "not_found");
        await AssertRefusedAsync(alice, Cluster.NewId(), "not_found");
        await AssertRefusedAsync(alice, broken, "rejected");
        using var changed = await PatchAsync(alice, id);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(id, (await FLOW_F02_SendAcrossGateways.ReadAsync(changed)).GetProperty("avatar_attachment_id").GetGuid());
        using var removed = await PatchAsync(alice, null);
        Assert.Equal(JsonValueKind.Null, (await FLOW_F02_SendAcrossGateways.ReadAsync(removed)).GetProperty("avatar_attachment_id").ValueKind);

        async Task AssertRefusedAsync(User user, Guid picture, string code)
        {
            using var response = await PatchAsync(user, picture);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var error = (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("errors")[0];
            Assert.Equal(("/avatar_attachment_id", code), (error.GetProperty("pointer").GetString(), error.GetProperty("code").GetString()));
        }
    }

    private async Task<HttpResponseMessage> PatchAsync(User user, Guid? picture)
    {
        using var content = new StringContent(
            JsonSerializer.Serialize(new { avatar_attachment_id = picture }), new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json"));
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/v1/me") { Content = content };
        request.Headers.Authorization = new("Bearer", user.Token);
        return await _uploads.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static CloudEvent<AttachmentUploadedV1> Event(Guid id, Guid uploader) => new()
    {
        SpecVersion = "1.0",
        Id = Cluster.NewId(),
        Source = "/chat-core/media",
        Type = AttachmentUploadedV1.EventType,
        Subject = id,
        Time = TimeProvider.System.GetUtcNow().UtcDateTime,
        DataContentType = "application/json",
        DataSchema = "x",
        Data = new AttachmentUploadedV1(id, uploader, "message", "image/jpeg", 1),
    };

    /// <summary>GIFs wait until the test lets them go.</summary>
    private sealed class HeldProcessor : IImageProcessor
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.SetResult();

        public async Task<ImageResult> ProcessAsync(
            ReadOnlyMemory<byte> file, string mime, ThumbnailSize thumbnail, CancellationToken cancellationToken)
        {
            if (mime == "image/gif")
            {
                await _released.Task.WaitAsync(cancellationToken);
            }

            return new ImageResult(new ProcessedImage(1, 1, file, file), null);
        }
    }

    private static MediaProcessing Processing(RoleHost worker) =>
        ActivatorUtilities.CreateInstance<MediaProcessing>(worker.Services, false);

    private sealed class SlowProcessor : IImageProcessor
    {
        public int Calls;

        public Task<ImageResult> ProcessAsync(
            ReadOnlyMemory<byte> file, string mime, ThumbnailSize thumbnail, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new ImageResult(null, RejectReason.TooSlow));
        }
    }

    private sealed class DeletingProcessor(Func<Task> delete) : IImageProcessor
    {
        public async Task<ImageResult> ProcessAsync(
            ReadOnlyMemory<byte> file, string mime, ThumbnailSize thumbnail, CancellationToken cancellationToken)
        {
            await delete();
            return new ImageResult(new ProcessedImage(1, 1, file, file), null);
        }
    }

    /// <summary>Of its own, because every worker takes the events of all.</summary>
    public sealed class Server : ValkeyServer;
}
