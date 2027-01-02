using System.Net;
using System.Text.Json;
using ChatCore.Notification.Application;
using ChatCore.Notification.Application.Ports;
using ChatCore.Notification.Domain;
using ChatCore.Notification.Infrastructure;
using ChatCore.Platform.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatCore.IntegrationTests;

/// <summary>BR-020 without anything around it.</summary>
public sealed class BR020_PushRulesTests
{
    private static readonly DateTimeOffset _now = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly PushRules _rules = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));
    private static readonly PushSituation _away =
        new(IsMuted: false, IsActive: false, NewestSeq: 7, LastBefore: 0, FirstAfter: _now.AddSeconds(-1), LastPushAt: null);

    private static PushDecision Decide(PushSituation situation) => PushDecision.For(situation, _rules, _now);

    [Fact]
    public void Whoever_is_away_is_told_at_once() => Assert.Equal(new PushDecision(PushVerdict.Send, 7), Decide(_away));

    [Fact]
    public void Nothing_unread_is_nothing_to_say() =>
        Assert.Equal(new PushDecision(PushVerdict.Nothing), Decide(_away with { NewestSeq = null }));

    [Fact]
    public void Muted_counts_also_for_what_came_before_and_more_than_everything_else() =>
        Assert.Equal(new PushDecision(PushVerdict.Nothing, 7), Decide(_away with { IsMuted = true, IsActive = true }));

    [Theory]
    [InlineData(-9, 1)]
    [InlineData(-10, null)]
    public void One_push_in_10_seconds(int last, int? again) => Assert.Equal(
        again is { } seconds
            ? new PushDecision(PushVerdict.Later, null, _now.AddSeconds(seconds))
            : new PushDecision(PushVerdict.Send, 7),
        Decide(_away with { LastPushAt = _now.AddSeconds(last) }));

    [Fact]
    public void Whoever_is_active_has_seen_what_is_older_than_30_seconds_and_the_rest_is_decided_when_it_is()
    {
        var active = _away with { IsActive = true, LastBefore = 5, FirstAfter = _now.AddSeconds(-12) };

        Assert.Equal(new PushDecision(PushVerdict.Later, 5, _now.AddSeconds(18)), Decide(active));
        Assert.Equal(new PushDecision(PushVerdict.Nothing, 5), Decide(active with { FirstAfter = null }));
        Assert.Equal(new PushDecision(PushVerdict.Later, null, _now.AddSeconds(18)), Decide(active with { LastBefore = 0 }));
    }

    [Fact]
    public void Whoever_has_left_is_not_told_what_they_have_seen()
    {
        Assert.Equal(new PushDecision(PushVerdict.Nothing, 7), Decide(_away with { LastBefore = 7, FirstAfter = null }));
        Assert.Equal(new PushDecision(PushVerdict.Send, 7), Decide(_away with { LastBefore = 5 }));
    }

    [Theory]
    [InlineData(-2, -30)] // Visible now: the younger ones wait for the second look.
    [InlineData(-45, -45)] // The look is late.
    public void Seen_is_what_was_sent_before_the_page_was_visible_last(int lastVisible, int seenUntil) =>
        Assert.Equal(_now.AddSeconds(seenUntil), _rules.SeenUntil(_now.AddSeconds(lastVisible), _now));

    [Fact]
    public void Nothing_is_seen_by_somebody_about_whom_nothing_is_known() =>
        Assert.Equal(DateTimeOffset.UnixEpoch, _rules.SeenUntil(null, _now));
}

/// <summary>The words, as in the approved sketch (design.md §4).</summary>
public sealed class PushTextTests
{
    private static PushText Write(
        string type,
        object content,
        bool isGroup = false,
        long unread = 1,
        bool isVietnamese = true,
        bool quotes = true,
        string name = "Minh Thư",
        string fallback = "") => PushText.For(
            new PushSubject(
                isGroup, isGroup ? "Đà Lạt cuối tuần" : name, name, unread, type,
                JsonSerializer.SerializeToElement(content, WireJson.Options), fallback),
            isVietnamese,
            quotes);

    private static object[] Text(string text) => [new { type = "text", text }];

    private static object[] File(string name, string? caption = null)
    {
        var file = new { type = "attachment", attachment_id = Guid.Empty, info = new { name, mime = "x/y" } };
        return caption is null ? [file] : [file, new { type = "text", text = caption }];
    }

    [Fact]
    public void One_and_several_in_both_languages()
    {
        Assert.Equal(new PushText("Minh Thư", "Mai nhé"), Write("text", Text("Mai nhé")));
        Assert.Equal(new PushText("Minh Thư · 3 tin mới", "Mai nhé"), Write("text", Text("Mai nhé"), unread: 3));
        Assert.Equal(new PushText("Minh Thư · 3 new", "Mai nhé"), Write("text", Text("Mai nhé"), unread: 3, isVietnamese: false));
        Assert.Equal("Minh Thư · 99+ tin mới", Write("text", Text("x"), unread: 100).Title);
        Assert.Equal(new PushText("Đà Lạt cuối tuần", "Minh Thư: Mai nhé"), Write("text", Text("Mai nhé"), isGroup: true));
    }

    [Fact]
    public void Pictures_files_and_types_of_a_newer_server()
    {
        Assert.Equal("Ảnh", Write("media", File("a.jpg")).Body);
        Assert.Equal("Ảnh: Hồ sáng nay", Write("media", File("a.jpg", "Hồ sáng nay")).Body);
        Assert.Equal("Picture: The lake", Write("media", File("a.jpg", "The lake"), isVietnamese: false).Body);
        Assert.Equal("kế-hoạch.pdf", Write("file", File("kế-hoạch.pdf", "đây")).Body);
        Assert.Equal("Minh Thư: a.pdf", Write("file", File("a.pdf"), isGroup: true).Body);
        Assert.Equal("[Poll] When?", Write("poll", Text("x"), fallback: "[Poll] When?").Body);
        Assert.Equal("Tin nhắn mới", Write("poll", Text("x")).Body);
    }

    [Theory]
    [InlineData(false, 1, true, "Tin nhắn mới từ Minh Thư")]
    [InlineData(false, 3, true, "3 tin nhắn mới từ Minh Thư")]
    [InlineData(true, 1, true, "Tin nhắn mới trong Đà Lạt cuối tuần")]
    [InlineData(true, 3, true, "3 tin nhắn mới trong Đà Lạt cuối tuần")]
    [InlineData(false, 1, false, "New message from Minh Thư")]
    [InlineData(true, 3, false, "3 new messages in Đà Lạt cuối tuần")]
    public void TH18_without_what_it_says_there_is_nothing_of_the_message(
        bool isGroup, int unread, bool isVietnamese, string body)
    {
        foreach (var (type, content) in new[] { ("text", Text("secret")), ("media", File("secret.jpg", "secret")), ("file", File("secret.pdf")) })
        {
            Assert.Equal(
                new PushText("chat-core", body),
                Write(type, content, isGroup, unread, isVietnamese, quotes: false, fallback: "secret"));
        }
    }

    public static TheoryData<string> LongTexts => new(
        string.Concat(Enumerable.Repeat("Nghiêng nghiêng đường ướt ", 200)),
        string.Concat(Enumerable.Repeat("👩‍👩‍👧‍👦", 300)),
        string.Concat(Enumerable.Repeat("e\u0323\u0302", 2_000)),
        new string('"', 4_000),
        new string('\u0001', 4_000),
        "a" + new string('\u0301', 3_900));

    [Theory]
    [MemberData(nameof(LongTexts))]
    public void Long_text_fits_and_is_cut_between_characters(string text)
    {
        var written = Write("text", Text(text), isGroup: true, unread: 100, name: new string('"', 64));

        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new PushPayload(written.Title, written.Body, Guid.Empty.ToString()), WireJson.Options);
        Assert.InRange(payload.Length, 1, 4_096 - 103);
        Assert.EndsWith("…", written.Body, StringComparison.Ordinal);
        var kept = written.Body[..^1];
        var whole = $"{new string('"', 64)}: {text}";
        Assert.StartsWith(kept, whole, StringComparison.Ordinal);
        // The boundaries of both are the same, so nothing was cut in the middle.
        var boundaries = global::System.Globalization.StringInfo.ParseCombiningCharacters(whole);
        Assert.Contains(kept.Length, boundaries);
    }

    [Fact]
    public void Text_that_fits_stays_as_it_is()
    {
        Assert.Equal(new string('ệ', 300), PushText.Cut(new string('ệ', 300), 1_000));
        Assert.Equal(new string('ệ', 299) + "…", PushText.Cut(new string('ệ', 301), 1_000));
        Assert.Equal("", PushText.Cut("", 10));
    }

    [Fact]
    public void Topic_is_as_long_as_allowed_and_tells_the_push_service_nothing()
    {
        var (anh, binh, group) = (Cluster.NewId(), Cluster.NewId(), Cluster.NewId());

        Assert.Matches("^[A-Za-z0-9_-]{32}$", PushDispatcher.TopicOf(anh, group));
        Assert.Equal(PushDispatcher.TopicOf(anh, group), PushDispatcher.TopicOf(anh, group));
        Assert.NotEqual(PushDispatcher.TopicOf(anh, group), PushDispatcher.TopicOf(binh, group));
    }
}

/// <summary>FM-06: a push service that is broken is left alone for a while, and only that one.</summary>
public sealed class WebPushProviderTests : IDisposable
{
    private readonly PushServices _services = new();
    private readonly MovedClock _clock = new();
    private readonly VapidSignatures _signatures;
    private readonly ServiceProvider _provider;
    private readonly WebPushProvider _push;
    private readonly PushBrowser _browser = new();

    public WebPushProviderTests()
    {
        _signatures = new VapidSignatures(
            VapidKeyPair.Parse(VapidKeys.Current.Public, VapidKeys.Current.Private)!, PushServices.Contact, _clock);
        _provider = new ServiceCollection()
            .AddMetrics()
            .AddTransient<WithoutBody>()
            .AddHttpClient(WebPushProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _services)
            .AddHttpMessageHandler<WithoutBody>().Services
            .BuildServiceProvider();
        _push = new WebPushProvider(
            _provider.GetRequiredService<IHttpClientFactory>(),
            PushHosts.Parse(PushServices.AllHosts)!,
            _signatures,
            ActivatorUtilities.CreateInstance<PushServiceMetrics>(_provider),
            _clock,
            NullLogger<WebPushProvider>.Instance);
    }

    public void Dispose()
    {
        _browser.Dispose();
        _signatures.Dispose();
        _provider.Dispose();
        _services.Dispose();
    }

    private Task<PushResult> SendAsync(string host = PushServices.Host) => _push.SendAsync(
        new PushAddress($"https://{host}/x", _browser.PublicKey, Base64(_browser.Secret)),
        new PushContent("{}"u8.ToArray(), "topic", TimeSpan.FromMinutes(5)),
        TestContext.Current.CancellationToken);

    private static string Base64(byte[] bytes) => global::System.Buffers.Text.Base64Url.EncodeToString(bytes);

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, nameof(PushOutcome.Failed))]
    [InlineData(HttpStatusCode.TooManyRequests, nameof(PushOutcome.RateLimited))]
    public async Task Broken_service_is_left_alone_and_tried_again_later(HttpStatusCode status, string outcome)
    {
        _services.AnswerWith(request => PushServices.Status(
            request.Address.Contains(PushServices.Host, StringComparison.Ordinal) ? status : HttpStatusCode.Created));
        for (var request = 0; request < 10; request++)
        {
            Assert.Equal(outcome, (await SendAsync()).Outcome.ToString());
        }

        var refused = await SendAsync();
        Assert.Equal(PushOutcome.Busy, refused.Outcome);
        Assert.InRange(refused.RetryAfter!.Value.TotalSeconds, 10, 15);
        Assert.Equal(10, _services.Requests.Count);
        Assert.Equal(PushOutcome.Sent, (await SendAsync(PushServices.OtherHost)).Outcome);

        _services.AnswerWith(_ => PushServices.Status(HttpStatusCode.Created));
        _clock.Move(16);
        Assert.Equal(PushOutcome.Sent, (await SendAsync()).Outcome);
        Assert.Equal(PushOutcome.Sent, (await SendAsync()).Outcome);
    }

    [Fact]
    public async Task What_single_subscriptions_cause_does_not_stop_the_service_for_everybody()
    {
        var answers = 0;
        _services.Answer = (_, _) => (answers++ % 4) switch
        {
            0 => Task.FromResult(PushServices.Status(HttpStatusCode.Gone)),
            1 => Task.FromResult(PushServices.Status(HttpStatusCode.BadRequest)),
            2 => Task.FromResult(PushServices.Status(HttpStatusCode.Forbidden)),
            _ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "Anybody can store a name that does not exist"),
        };
        for (var request = 0; request < 40; request++)
        {
            Assert.NotEqual(PushOutcome.Busy, (await SendAsync($"h{request}.many.test")).Outcome);
        }
    }

    [Fact]
    public async Task All_hosts_of_one_service_share_its_limit()
    {
        _services.AnswerWith(_ => PushServices.Status(HttpStatusCode.InternalServerError));
        for (var request = 0; request < 10; request++)
        {
            await SendAsync($"h{request}.many.test");
        }

        Assert.Equal(PushOutcome.Busy, (await SendAsync("another.many.test")).Outcome);
    }

    [Fact]
    public async Task Long_answer_is_not_read()
    {
        _services.AnswerWith(_ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StreamContent(new Endless()) });

        Assert.Equal(PushOutcome.Rejected, (await SendAsync()).Outcome);
    }

    [Fact]
    public async Task One_signature_serves_many_pushes_and_is_renewed_in_time()
    {
        await SendAsync();
        await SendAsync();
        _clock.Move(11.5 * 3600);
        await SendAsync();

        var tokens = _services.Requests.Select(request => request.Headers.Authorization!.Parameter).ToArray();
        Assert.Equal(tokens[0], tokens[1]);
        Assert.NotEqual(tokens[1], tokens[2]);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com.evil.example/x")]
    [InlineData("http://push.test/x")]
    [InlineData("https://push.test:8443/x")]
    [InlineData("https://127.0.0.1/x")]
    public async Task INV40_checked_again_before_sending(string endpoint)
    {
        var result = await _push.SendAsync(
            new PushAddress(endpoint, _browser.PublicKey, Base64(_browser.Secret)),
            new PushContent("{}"u8.ToArray(), "topic", TimeSpan.FromMinutes(5)),
            TestContext.Current.CancellationToken);

        Assert.Equal(PushOutcome.NotAllowed, result.Outcome);
        Assert.Empty(_services.Requests);
    }

    private sealed class Endless : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => 0; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Somebody reads it");

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
