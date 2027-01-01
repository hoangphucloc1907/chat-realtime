using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;

namespace ChatCore.IntegrationTests;

/// <summary>FR-043, FR-044, BR-012, INV-32, TH-06: files go directly to the storage and are checked before they count (flow F09).</summary>
public sealed class AT_FR043_Uploads(Cluster cluster, ObjectStorageFixture storage) : IClassFixture<Cluster>, IAsyncLifetime
{
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private static readonly byte[] _png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly HttpClient _browser = new();
    private RoleHost _api = null!;

    public async ValueTask InitializeAsync()
    {
        await storage.StartedAsync();
        _api = Start();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task File_goes_to_the_storage_and_is_uploaded_after_the_check()
    {
        var alice = User.Create();
        var created = await CreateAsync(alice, _png.Length, "image/png", "Ảnh đi Đà Lạt.png");
        Assert.Equal("pending", created.GetProperty("attachment").GetProperty("status").GetString());
        var form = created.GetProperty("upload");
        Assert.StartsWith(storage.Endpoint, form.GetProperty("url").GetString());
        Assert.DoesNotContain("Lạt", form.GetRawText(), StringComparison.Ordinal);
        Assert.InRange(
            form.GetProperty("expires_at").GetDateTimeOffset() - TimeProvider.System.GetUtcNow(),
            TimeSpan.FromMinutes(9),
            TimeSpan.FromMinutes(10));

        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(form, _png));
        var completed = await CompletedAsync(alice, IdOf(created));

        Assert.Equal("uploaded", completed.GetProperty("status").GetString());
        Assert.Equal("Ảnh đi Đà Lạt.png", completed.GetProperty("name").GetString());
        Assert.Equal("image/png", completed.GetProperty("mime").GetString());
        var data = JsonDocument.Parse((await cluster.QueryAsync<string>(
            $"SELECT payload::text FROM platform.outbox_events WHERE aggregate_id = '{IdOf(created)}'"))!).RootElement;
        Assert.Equal("image/png", data.GetProperty("detected_mime").GetString());
        Assert.Equal(alice.Id, data.GetProperty("uploader_id").GetGuid());
        Assert.Equal(_png, await ReadAsync(await KeyAsync(IdOf(created))));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task Storage_itself_refuses_another_size_than_declared(int difference)
    {
        var alice = User.Create();
        var created = await CreateAsync(alice, _png.Length, "image/png");

        var answer = await UploadAsync(created.GetProperty("upload"), new byte[_png.Length + difference]);

        Assert.Equal(HttpStatusCode.BadRequest, answer);
        await RefusedAsync(alice, IdOf(created), HttpStatusCode.UnprocessableEntity, "attachment.not_uploaded");
        // Nothing is lost: the right file can still come.
        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(created.GetProperty("upload"), _png));
        await CompletedAsync(alice, IdOf(created));
    }

    [Fact]
    public async Task BR012_storage_refuses_a_file_over_25_MB_and_takes_one_of_exactly_25()
    {
        const int Limit = 25 * 1024 * 1024;
        var alice = User.Create();
        using var refused = await RequestAsync(alice, Limit + 1, "image/png");
        await AssertProblemAsync(refused, HttpStatusCode.RequestEntityTooLarge, "attachment.too_large");

        var created = await CreateAsync(alice, Limit, "image/png");
        var file = new byte[Limit + 1];
        _png.CopyTo(file, 0);
        Assert.Equal(HttpStatusCode.BadRequest, await UploadAsync(created.GetProperty("upload"), file));
        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(created.GetProperty("upload"), file[..Limit]));
        await CompletedAsync(alice, IdOf(created));
    }

    [Theory]
    [InlineData("key")]
    [InlineData("Content-Type")]
    [InlineData("Policy")]
    [InlineData("x-amz-signature")]
    public async Task Form_works_only_as_it_was_signed(string field)
    {
        var created = await CreateAsync(User.Create(), _png.Length, "image/png");

        var answer = await UploadAsync(created.GetProperty("upload"), _png, field);

        Assert.InRange((int)answer, 400, 403);
    }

    [Theory]
    [InlineData("image/png", "<html><script>alert(1)</script>", "attachment.type_mismatch")]
    [InlineData("application/pdf", "MZ\0\0 a program", "attachment.type_not_allowed")]
    [InlineData("text/plain", "\u007fELF\0", "attachment.type_not_allowed")]
    [InlineData("text/plain", "%PDF-1.7", "attachment.type_mismatch")]
    [InlineData("application/zip", "PK\u0003\u0004 cut off", "attachment.type_not_allowed")]
    [InlineData("text/plain", "\u00FF\u00FEMZ\u0000\u0000a program", "attachment.type_not_allowed")] // With the mark of UTF-16.
    public async Task TH06_content_of_another_type_is_refused_and_deleted(string mime, string content, string code)
    {
        var alice = User.Create();
        var file = Encoding.Latin1.GetBytes(content);
        var created = await CreateAsync(alice, file.Length, mime);
        var key = await KeyAsync(IdOf(created));
        await UploadAsync(created.GetProperty("upload"), file);

        await RefusedAsync(alice, IdOf(created), HttpStatusCode.UnsupportedMediaType, code);

        Assert.Null(await ReadAsync(key));
        Assert.Equal("rejected", await StatusAsync(IdOf(created)));
        Assert.Equal(0, await EventsAsync(IdOf(created)));
        // The same answer again, also when the right file is sent now.
        await UploadAsync(created.GetProperty("upload"), file);
        await RefusedAsync(alice, IdOf(created), HttpStatusCode.UnsupportedMediaType, code);
    }

    [Fact]
    public async Task Office_documents_are_told_from_other_archives()
    {
        var alice = User.Create();
        await AssertTypeAsync(Docx, Archive("[Content_Types].xml", "word/document.xml"), "uploaded");
        await AssertTypeAsync(Docx, Archive("[Content_Types].xml", "xl/workbook.xml"), "rejected");
        await AssertTypeAsync(Docx, Archive("readme.txt"), "rejected");
        await AssertTypeAsync(Docx, Archive("word/document.xml", "word/vbaProject.bin"), "rejected");
        await AssertTypeAsync("application/x-zip-compressed", Archive("readme.txt"), "uploaded");
        await AssertTypeAsync(Docx, Archive("word/document2.xml"), "uploaded"); // As Word for the web writes it.
        await AssertTypeAsync(Docx, Archive("word/documentation.xml"), "rejected");
        // Macros behind so many names that the list of files is not read to its end.
        string[] filler = [.. Enumerable.Range(0, 40).Select(number => $"{number}{new string('x', 30_000)}")];
        await AssertTypeAsync(Docx, Archive(["word/document.xml", .. filler, "word/vbaProject.bin"]), "rejected");
        await AssertTypeAsync("text/plain", [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("Tối nay đi Đà Lạt 👋\r\n")], "uploaded");
        await AssertTypeAsync(
            "text/plain", [.. Encoding.BigEndianUnicode.Preamble, .. Encoding.BigEndianUnicode.GetBytes(new string('ạ', 9_000))], "uploaded");
        await AssertTypeAsync("text/csv", Encoding.UTF8.GetBytes("tên;tuổi\r\nÁnh;30\r\n"), "uploaded");

        async Task AssertTypeAsync(string mime, byte[] file, string status)
        {
            var created = await CreateAsync(alice, file.Length, mime);
            await UploadAsync(created.GetProperty("upload"), file);
            using var response = await CompleteAsync(alice, IdOf(created));
            Assert.Equal(status, await StatusAsync(IdOf(created)));
        }
    }

    [Fact]
    public async Task File_cannot_be_exchanged_after_the_check()
    {
        var alice = User.Create();
        var created = await CreateAsync(alice, _png.Length, "image/png");
        await UploadAsync(created.GetProperty("upload"), _png);
        await CompletedAsync(alice, IdOf(created));

        // The form still works, but what it writes belongs to nothing.
        var other = Encoding.ASCII.GetBytes("<script>1</s");
        Assert.Equal(_png.Length, other.Length);
        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(created.GetProperty("upload"), other));

        await CompletedAsync(alice, IdOf(created));
        Assert.Equal(_png, await ReadAsync(await KeyAsync(IdOf(created))));
    }

    [Fact]
    public async Task Completing_twice_also_at_the_same_time_gives_one_answer_and_one_event()
    {
        for (var round = 0; round < 5; round++)
        {
            var alice = User.Create();
            var created = await CreateAsync(alice, _png.Length, "image/png");
            await UploadAsync(created.GetProperty("upload"), _png);

            var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CompletedAsync(alice, IdOf(created))));
            var again = await CompletedAsync(alice, IdOf(created));

            Assert.All(answers, answer => Assert.Equal(again.GetRawText(), answer.GetRawText()));
            Assert.Equal(1, await EventsAsync(IdOf(created)));
            Assert.Equal(_png, await ReadAsync(await KeyAsync(IdOf(created))));
        }
    }

    [Fact]
    public async Task Upload_of_somebody_else_looks_like_one_that_does_not_exist()
    {
        var (alice, bob) = (User.Create(), User.Create());
        var created = await CreateAsync(alice, _png.Length, "image/png");
        await UploadAsync(created.GetProperty("upload"), _png);

        await RefusedAsync(bob, IdOf(created), HttpStatusCode.NotFound, "not_found");
        await RefusedAsync(bob, Cluster.NewId(), HttpStatusCode.NotFound, "not_found");
        Assert.Equal("pending", await StatusAsync(IdOf(created)));

        using var anonymous = await CompleteAsync(null, IdOf(created));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await CompletedAsync(alice, IdOf(created));
    }

    [Theory]
    [InlineData("", 1, "image/png", "message", HttpStatusCode.BadRequest, "/name")]
    [InlineData("exe\u202Egnp.x", 1, "image/png", "message", HttpStatusCode.BadRequest, "/name")]
    [InlineData("a", 0, "image/png", "message", HttpStatusCode.BadRequest, "/size_bytes")]
    [InlineData("a", 1, "image/png", "other", HttpStatusCode.BadRequest, "/purpose")]
    [InlineData("a", 1, null, "message", HttpStatusCode.BadRequest, "/mime")]
    [InlineData("a", 1, "image/svg+xml", "message", HttpStatusCode.UnsupportedMediaType, null)]
    [InlineData("a", 1, "text/html", "message", HttpStatusCode.UnsupportedMediaType, null)]
    [InlineData("a", 1, "application/pdf", "avatar", HttpStatusCode.UnsupportedMediaType, null)]
    public async Task Request_that_cannot_succeed_is_refused_before_the_upload(
        string name, long size, string? mime, string purpose, HttpStatusCode status, string? field)
    {
        using var response = await RequestAsync(User.Create(), size, mime, name, purpose);

        Assert.Equal(status, response.StatusCode);
        var problem = await FLOW_F02_SendAcrossGateways.ReadAsync(response);
        if (field is not null)
        {
            Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("pointer").GetString());
        }
    }

    [Fact]
    public async Task Repeated_request_brings_the_same_attachment_with_a_new_form()
    {
        var (alice, key) = (User.Create(), $"{Cluster.NewId()}");
        using var first = await RequestAsync(alice, _png.Length, "image/png", key: key);
        using var second = await RequestAsync(alice, _png.Length, "image/png", key: key);
        using var other = await RequestAsync(alice, _png.Length + 1, "image/png", key: key);

        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var repeated = await FLOW_F02_SendAcrossGateways.ReadAsync(second);
        Assert.Equal(IdOf(await FLOW_F02_SendAcrossGateways.ReadAsync(first)), IdOf(repeated));
        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(repeated.GetProperty("upload"), _png));
        await CompletedAsync(alice, IdOf(repeated));
        Assert.False(other.IsSuccessStatusCode);

        // After the check no form leads to the file any more.
        using var late = await RequestAsync(alice, _png.Length, "image/png", key: key);
        var form = (await FLOW_F02_SendAcrossGateways.ReadAsync(late)).GetProperty("upload");
        Assert.NotEqual(await KeyAsync(IdOf(repeated)), form.GetProperty("fields").GetProperty("key").GetString());
        // Always the same place, so that repeating the request does not get around the limit of uploads.
        using var later = await RequestAsync(alice, _png.Length, "image/png", key: key);
        Assert.Equal(
            form.GetProperty("fields").GetProperty("key").GetString(),
            (await FLOW_F02_SendAcrossGateways.ReadAsync(later)).GetProperty("upload").GetProperty("fields").GetProperty("key").GetString());
        Assert.DoesNotContain(
            storage.Endpoint,
            await cluster.QueryAsync<string>($"SELECT string_agg(response_body::text, '') FROM platform.idempotency_keys WHERE user_id = '{alice.Id}'"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task BR025_uploads_are_limited_and_the_flag_switches_them_off()
    {
        var alice = User.Create();
        var limited = Start(("RateLimits:UploadPerUser:Permits", "1"));
        using var first = await RequestAsync(alice, 1, "text/plain", api: limited);
        using var second = await RequestAsync(alice, 1, "text/plain", api: limited);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);

        using var off = await RequestAsync(User.Create(), 1, "text/plain", api: Start(("Features:media.uploads", "false")));
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
    }

    [Fact]
    public async Task Storage_that_does_not_answer_is_503_and_the_report_can_be_repeated()
    {
        var alice = User.Create();
        var created = await CreateAsync(alice, _png.Length, "image/png");
        Assert.Equal(HttpStatusCode.NoContent, await UploadAsync(created.GetProperty("upload"), _png));
        var broken = Start(("ObjectStorage:Endpoint", "http://127.0.0.1:1"));

        using var response = await cluster.CallAsync(
            HttpMethod.Post, $"/v1/attachments/{IdOf(created)}/complete", alice, api: broken);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "attachment.storage_unavailable");
        await CompletedAsync(alice, IdOf(created));
    }

    [Fact]
    public async Task ADR0021_each_role_has_a_key_with_only_its_own_permissions()
    {
        await storage.RunInitAsync(); // Every start of Compose runs it again.
        using var api = storage.Connect(ObjectStorageFixture.Api);
        using var worker = storage.Connect(ObjectStorageFixture.Worker);
        var key = $"{Cluster.NewId()}";
        Assert.True(await WriteAsync(api, "uploads", key));
        Assert.True(await CanReadAsync(api, "uploads", key));
        Assert.True(await CanReadAsync(worker, "uploads", key));
        Assert.True(await WriteAsync(worker, "media", key));

        Assert.False(await WriteAsync(worker, "uploads", key));
        Assert.False(await SucceedsAsync(() => worker.DeleteObjectAsync("uploads", key)));
        Assert.False(await CanReadAsync(worker, "media", key));
        Assert.True(await CanReadAsync(api, "media", key));
        Assert.False(await WriteAsync(api, "media", key));
        Assert.False(await SucceedsAsync(() => api.DeleteBucketAsync("uploads")));
        Assert.True(await CanReadAsync(api, "uploads", key));

        static Task<bool> WriteAsync(AmazonS3Client client, string bucket, string key) => SucceedsAsync(() =>
            client.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = "x" }));

        static Task<bool> CanReadAsync(AmazonS3Client client, string bucket, string key) => SucceedsAsync(async () =>
        {
            using var response = await client.GetObjectAsync(bucket, key);
        });

        static async Task<bool> SucceedsAsync(Func<Task> work)
        {
            try
            {
                await work();
                return true;
            }
            catch (AmazonS3Exception exception)
            {
                Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
                return false;
            }
        }
    }

    private static Guid IdOf(JsonElement created) => created.GetProperty("attachment").GetProperty("id").GetGuid();

    private static byte[] Archive(params string[] names)
    {
        using var content = new MemoryStream();
        using (var archive = new ZipArchive(content, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in names)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write("content"u8);
            }
        }

        return content.ToArray();
    }

    private RoleHost Start(params (string Key, string Value)[] settings) => cluster.Start(
        "api", [("ObjectStorage:Endpoint", storage.Endpoint), ("Public:FilesUrl", storage.Endpoint), .. settings]);

    /// <summary>As a browser does it: every field, then the file.</summary>
    private static async Task<HttpStatusCode> UploadAsync(JsonElement form, byte[] file, string? changed = null)
    {
        using var body = new MultipartFormDataContent();
        foreach (var field in form.GetProperty("fields").EnumerateObject())
        {
            var value = field.Value.GetString()!;
            // As long as before, so that only the signature can tell.
            body.Add(new StringContent(field.Name == changed ? $"{(value[0] == 'a' ? 'b' : 'a')}{value[1..]}" : value), field.Name);
        }

        Assert.True(changed is null || form.GetProperty("fields").TryGetProperty(changed, out _));
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        body.Add(content, "file", "x.png");
        using var response = await _browser.PostAsync(
            new Uri(form.GetProperty("url").GetString()!), body, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private Task<HttpResponseMessage> RequestAsync(
        User user, long size, string? mime, string name = "x", string purpose = "message", string? key = null, RoleHost? api = null) =>
        cluster.CallAsync(
            HttpMethod.Post, "/v1/attachments", user, new { name, size_bytes = size, mime, purpose }, key, api ?? _api);

    private async Task<JsonElement> CreateAsync(User user, long size, string mime, string name = "x")
    {
        using var response = await RequestAsync(user, size, mime, name);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private Task<HttpResponseMessage> CompleteAsync(User? user, Guid id) =>
        cluster.CallAsync(HttpMethod.Post, $"/v1/attachments/{id}/complete", user, api: _api);

    private async Task<JsonElement> CompletedAsync(User user, Guid id)
    {
        using var response = await CompleteAsync(user, id);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FLOW_F02_SendAcrossGateways.ReadAsync(response);
    }

    private async Task RefusedAsync(User user, Guid id, HttpStatusCode status, string code)
    {
        using var response = await CompleteAsync(user, id);
        await AssertProblemAsync(response, status, code);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await FLOW_F02_SendAcrossGateways.ReadAsync(response)).GetProperty("code").GetString());
    }

    private async Task<string> KeyAsync(Guid id) =>
        (await cluster.QueryAsync<string>($"SELECT object_key FROM media.attachments WHERE id = '{id}'"))!;

    private async Task<string> StatusAsync(Guid id) =>
        (await cluster.QueryAsync<string>($"SELECT status FROM media.attachments WHERE id = '{id}'"))!;

    private Task<long> EventsAsync(Guid id) => cluster.QueryAsync<long>(
        $"SELECT count(*) FROM platform.outbox_events WHERE aggregate_id = '{id}'");

    private async Task<byte[]?> ReadAsync(string key)
    {
        using var client = storage.Connect(ObjectStorageFixture.Api);
        try
        {
            using var response = await client.GetObjectAsync("uploads", key, TestContext.Current.CancellationToken);
            using var content = new MemoryStream();
            await response.ResponseStream.CopyToAsync(content, TestContext.Current.CancellationToken);
            return content.ToArray();
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
