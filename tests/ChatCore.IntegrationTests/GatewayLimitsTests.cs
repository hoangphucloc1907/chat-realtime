using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatCore.Realtime.Application;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>STORY-0401: hello, versions, capabilities and the limits of a connection (realtime-protocol §2, §4, §5, §12).</summary>
public sealed partial class GatewayLimitsTests(Cluster cluster) : IClassFixture<Cluster>
{
    private static readonly object _client = new { name = "test", version = "1.0.0" };

    [Fact]
    public async Task Hello_ok_has_only_the_capabilities_that_both_sides_know()
    {
        await using var gateway = cluster.Start(
            "gateway",
            services => services
                .AddSingleton(new GatewayCapability("receipts.v1"))
                .AddSingleton(new GatewayCapability("typing.v1")));
        await using var client = await RealtimeClient.OpenAsync(gateway, User.Create().Token);
        await client.SendAsync(
            "hello", new { client = _client, capabilities = (string[])["receipts.v1", "future.v9", "receipts.v1"] });

        var data = (await client.ReceiveAsync()).GetProperty("data");

        Assert.Equal(["receipts.v1"], data.GetProperty("capabilities").EnumerateArray().Select(item => item.GetString()));
        Assert.False(data.TryGetProperty("min_client_version", out _)); // The contract does not allow null.
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"capabilities":[]}""")]
    [InlineData("""{"client":{"name":"web"},"capabilities":[]}""")]
    [InlineData("""{"client":{"name":"web","version":1},"capabilities":[]}""")]
    [InlineData("""{"client":{"name":"web","version":"1"}}""")]
    [InlineData("""{"client":{"name":"web","version":"1"},"capabilities":"receipts.v1"}""")]
    [InlineData("""{"client":{"name":"web","version":"1"},"capabilities":[1]}""")]
    [InlineData("too many")]
    public async Task Hello_that_is_not_as_in_the_contract_gets_an_error_and_may_be_repeated(string data)
    {
        if (data == "too many")
        {
            data = JsonSerializer.Serialize(
                new { client = _client, capabilities = Enumerable.Range(0, 33).Select(number => $"c{number}") });
        }

        await using var client = await RealtimeClient.OpenAsync(cluster.Gateway1, User.Create().Token);
        var id = Cluster.NewId();
        await client.SendTextAsync($$"""{"v":1,"type":"hello","id":"{{id}}","data":{{data}}}""");

        AssertError(await client.ReceiveAsync(), "invalid_frame", id);
        await client.SendAsync("hello", new { client = _client, capabilities = Array.Empty<string>() });
        Assert.Equal("hello_ok", (await client.ReceiveAsync()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Second_hello_gets_an_error_and_changes_nothing()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());

        var id = await client.SendAsync("hello", new { client = _client, capabilities = Array.Empty<string>() });

        AssertError(await client.ReceiveAsync(), "invalid_frame", id);
        Assert.Empty(await client.DrainAsync());
    }

    [Theory]
    [InlineData("1.3.9", false)]
    [InlineData("1.4.0", true)]
    [InlineData("1.10", true)] // Numbers, not text.
    [InlineData("2.0.0-beta.1", true)]
    [InlineData("nonsense", false)]
    [InlineData("", false)]
    public async Task Client_older_than_the_minimum_is_closed_with_4009(string version, bool isSupported)
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:MinClientVersion", "1.4.0"));
        await using var client = await RealtimeClient.OpenAsync(gateway, User.Create().Token);
        await client.SendAsync("hello", new { client = new { name = "web", version }, capabilities = Array.Empty<string>() });

        if (isSupported)
        {
            var hello = await client.ReceiveAsync();
            Assert.Equal("1.4.0", hello.GetProperty("data").GetProperty("min_client_version").GetString());
        }
        else
        {
            Assert.Equal(4009, await client.WaitForCloseAsync());
        }
    }

    [Fact]
    public async Task Frames_that_need_a_capability_are_refused_or_ignored_without_it()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        var conversation = Cluster.NewId();

        await client.SendAsync("typing", new { conversation_id = conversation, state = "start" });
        var id = await client.SendAsync("presence_subscribe", new { user_ids = Array.Empty<Guid>() });

        // Nothing for typing (realtime-protocol §4).
        AssertError(await client.ReceiveAsync(), "capability_not_negotiated", id);
        // Frames of later stories: known to the contract, without an effect yet.
        await client.SendAsync("activity", new { state = "hidden" });
        await client.SendAsync("mark_read", new { conversation_id = conversation, seq = 1 });
        await client.SendAsync("ack_delivered", new { items = new[] { new { conversation_id = conversation, seq = 1 } } });
        Assert.Empty(await client.DrainAsync());
    }

    [Theory]
    [InlineData("""{"type":"ping","id":"0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f"}""")]
    [InlineData("""{"v":2,"type":"ping","id":"0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f"}""")]
    [InlineData("""{"v":1,"type":"ping"}""")]
    [InlineData("""{"v":1,"type":7,"id":"0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f"}""")]
    [InlineData("""{"v":1,"type":"ping","id":"x"}""")]
    public async Task Envelope_that_is_not_complete_gets_an_error_and_the_connection_stays(string text)
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());

        await client.SendTextAsync(text);

        AssertError(await client.ReceiveAsync(), "invalid_frame", answerTo: null);
        Assert.Empty(await client.DrainAsync());
    }

    [Fact]
    public async Task Frame_of_4096_bytes_is_read_and_one_byte_more_closes_with_1009_also_in_parts()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        var frame = $$"""{"v":1,"type":"future","id":"{{Cluster.NewId()}}","data":"@"}""";
        var largest = frame.Replace("@", new string('x', 4096 - frame.Length + 1), StringComparison.Ordinal);
        Assert.Equal(4096, Encoding.UTF8.GetByteCount(largest));
        await client.SendTextAsync(largest);
        Assert.Empty(await client.DrainAsync());

        await client.SendBytesAsync(new byte[3000], WebSocketMessageType.Text, isEnd: false);
        await client.SendBytesAsync(new byte[1097], WebSocketMessageType.Text);

        Assert.Equal(1009, await client.WaitForCloseAsync());
    }

    [Theory]
    [InlineData("binary", 4400)]
    [InlineData("too deep", 4400)]
    [InlineData("a name twice", 4400)]
    [InlineData("no UTF-8", 1007)] // From the WebSocket itself (RFC 6455 §8.1).
    public async Task Malformed_frames_close_the_connection(string what, int code)
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        var text = what switch
        {
            "too deep" => new string('[', 100) + new string(']', 100),
            "a name twice" => $$"""{"v":1,"v":1,"type":"ping","id":"{{Cluster.NewId()}}"}""",
            _ => "{}",
        };

        await client.SendBytesAsync(
            what == "no UTF-8" ? [0x22, 0xC3, 0x28, 0x22] : Encoding.UTF8.GetBytes(text),
            what == "binary" ? WebSocketMessageType.Binary : WebSocketMessageType.Text);

        Assert.Equal(code, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Frame_that_never_ends_closes_with_4400()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        await client.SendBytesAsync([(byte)'{'], WebSocketMessageType.Text, isEnd: false);
        for (var part = 0; part < 200; part++)
        {
            await client.SendBytesAsync([], WebSocketMessageType.Text, isEnd: false);
        }

        Assert.Equal(4400, await client.WaitForCloseAsync());
    }

    [Fact]
    public async Task Too_many_frames_get_one_error_with_the_time_to_wait_and_the_client_can_go_on()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        for (var frame = 0; frame < 100; frame++)
        {
            await client.SendAsync("future", new { frame });
        }

        var error = await client.ReceiveAsync();

        AssertError(error, "rate_limited", answerTo: null);
        Assert.True(error.GetProperty("data").GetProperty("retryable").GetBoolean());
        Assert.Equal(50, error.GetProperty("data").GetProperty("retry_after_ms").GetInt32());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Empty(await client.DrainAsync()); // One error, not sixty.
    }

    [Fact]
    public async Task Client_that_goes_on_for_10_seconds_is_closed_with_4029()
    {
        await using var client = await RealtimeClient.ConnectAsync(cluster.Gateway1, User.Create());
        var closed = client.WaitForCloseAsync(TimeSpan.FromSeconds(30));
        var watch = Stopwatch.StartNew();
        try
        {
            while (!closed.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(25))
            {
                await client.SendAsync("future", new { });
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
        }
        catch (WebSocketException)
        {
            // Closed while sending.
        }

        Assert.Equal(4029, await closed);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(16));
    }

    [Fact]
    public async Task Client_that_neither_sends_nor_answers_the_close_frame_is_removed()
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:IdleTimeoutSeconds", "1"));
        var connections = gateway.Services.GetRequiredService<LocalConnections>();
        await using var client = await RealtimeClient.ConnectAsync(gateway, User.Create());
        Assert.Equal(1, connections.Total);
        var watch = Stopwatch.StartNew();

        // It does not read, so it does not see the close frame either, like a phone without a network.
        await EventSystem.EventuallyAsync(
            () => Task.FromResult(connections.Total == 0), "the connection is gone");

        // 1 s of silence and 5 s for the answer to the close frame.
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task Pings_keep_a_connection_open_beyond_the_idle_timeout()
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:IdleTimeoutSeconds", "2"));
        await using var client = await RealtimeClient.ConnectAsync(gateway, User.Create());

        for (var ping = 0; ping < 4; ping++)
        {
            await Task.Delay(1_000, TestContext.Current.CancellationToken);
            Assert.Empty(await client.DrainAsync());
        }
    }

    [Fact]
    public async Task Gateway_with_too_many_connections_is_not_ready_and_keeps_those_it_has()
    {
        await using var gateway = cluster.Start("gateway", ("Gateway:MaxConnections", "2"));
        using var http = new HttpClient { BaseAddress = gateway.Client.BaseAddress };
        await using var first = await RealtimeClient.ConnectAsync(gateway, User.Create());
        Assert.Equal(HttpStatusCode.OK, await ReadyAsync());

        // Before hello, too: it has a socket and a buffer.
        await using (await RealtimeClient.OpenAsync(gateway, User.Create().Token))
        {
            await EventSystem.EventuallyAsync(
                async () => await ReadyAsync() == HttpStatusCode.ServiceUnavailable, "the gateway is not ready");
            Assert.Empty(await first.DrainAsync());
        }

        await EventSystem.EventuallyAsync(
            async () => await ReadyAsync() == HttpStatusCode.OK, "the gateway is ready again");

        async Task<HttpStatusCode> ReadyAsync()
        {
            using var response = await http.GetAsync("/health/ready", TestContext.Current.CancellationToken);
            return response.StatusCode;
        }
    }

    [Fact]
    public void Every_close_code_is_in_the_protocol()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "ChatCore.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var protocol = File.ReadAllText(Path.Combine(root, "docs/03-design/realtime-protocol.md"));
        var documented = CodeRow().Matches(protocol[protocol.IndexOf("**Close codes:**", StringComparison.Ordinal)..])
            .Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));

        Assert.Empty(Enum.GetValues<CloseCode>().Select(code => (int)code).Except(documented));
    }

    private static void AssertError(JsonElement frame, string code, Guid? answerTo)
    {
        Assert.Equal("error", frame.GetProperty("type").GetString());
        Assert.Equal(code, frame.GetProperty("data").GetProperty("code").GetString());
        var reference = frame.GetProperty("ref");
        Assert.Equal(answerTo, reference.ValueKind == JsonValueKind.Null ? null : reference.GetGuid());
    }

    [GeneratedRegex(@"^\| `(\d{4})` \|", RegexOptions.Multiline)]
    private static partial Regex CodeRow();
}

/// <summary>The same limit with a clock of the test (BR-025).</summary>
public sealed class FrameLimiterTests
{
    private readonly Clock _time = new();

    [Fact]
    public void Forty_at_once_and_then_twenty_per_second()
    {
        var limiter = new FrameLimiter(_time);
        Assert.Equal(40, Send(limiter, 100));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(20, Send(limiter, 100));
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(40, Send(limiter, 100)); // Never more than the burst.
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(25, true)]
    [InlineData(1000, true)]
    public void Only_a_client_above_the_rate_for_10_seconds_is_abusive(int perSecond, bool isAbusive)
    {
        var limiter = new FrameLimiter(_time);
        Send(limiter, 40);
        var seconds = SecondsUntilAbusive(limiter, perSecond, limit: 60);

        Assert.Equal(isAbusive, seconds is not null);
        if (seconds is { } after)
        {
            Assert.InRange(after, 10, 12);
        }
    }

    [Fact]
    public void Client_that_slows_down_begins_anew()
    {
        var limiter = new FrameLimiter(_time);
        for (var round = 0; round < 5; round++)
        {
            Assert.Null(SecondsUntilAbusive(limiter, perSecond: 100, limit: 8));
            _time.Advance(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public void Answers_at_most_once_per_second()
    {
        var limiter = new FrameLimiter(_time);
        var answers = 0;
        for (var frame = 0; frame < 500; frame++)
        {
            answers += limiter.Count() is FrameDecision.Refused ? 1 : 0;
            _time.Advance(TimeSpan.FromMilliseconds(10));
        }

        Assert.InRange(answers, 4, 6);
    }

    private static int Send(FrameLimiter limiter, int frames) =>
        Enumerable.Range(0, frames).Count(_ => limiter.Count() is FrameDecision.Allowed);

    private double? SecondsUntilAbusive(FrameLimiter limiter, int perSecond, int limit)
    {
        for (var frame = 0; frame < perSecond * limit; frame++)
        {
            _time.Advance(TimeSpan.FromSeconds(1.0 / perSecond));
            if (limiter.Count() is FrameDecision.Abusive)
            {
                return (double)frame / perSecond;
            }
        }

        return null;
    }

    private sealed class Clock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan time) => _ticks += time.Ticks;
    }
}
