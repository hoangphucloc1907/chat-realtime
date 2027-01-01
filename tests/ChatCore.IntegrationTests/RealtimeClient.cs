using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>A minimal chatcore.v1 client (realtime-protocol §2–§6).</summary>
public sealed class RealtimeClient : IAsyncDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);
    private readonly ClientWebSocket _socket = new();
    private readonly Queue<JsonElement> _early = new();
    private HttpMessageInvoker? _connector;

    /// <summary>What the test hosts allow, unless a test says otherwise.</summary>
    public const string DefaultOrigin = "http://localhost";

    public static async Task<RealtimeClient> OpenAsync(
        RoleHost gateway, string ticket, string? origin = DefaultOrigin, bool isSlow = false)
    {
        var client = new RealtimeClient();
        if (isSlow)
        {
            client._connector = new HttpMessageInvoker(new SocketsHttpHandler { ConnectCallback = ConnectSlowlyAsync });
        }

        client._socket.Options.AddSubProtocol("chatcore.v1");
        client._socket.Options.CollectHttpResponseDetails = true;
        if (origin is not null)
        {
            client._socket.Options.SetRequestHeader("Origin", origin);
        }

        try
        {
            await client._socket.ConnectAsync(
                new Uri($"{gateway.RealtimeUrl}?ticket={ticket}"),
                client._connector,
                TestContext.Current.CancellationToken);
        }
        catch (WebSocketException) when (client._socket.HttpStatusCode != default)
        {
            // Refused with an HTTP status, which the test looks at.
        }

        return client;
    }

    /// <summary>The answer to the handshake; 101 when it was completed.</summary>
    public HttpStatusCode HandshakeStatus => _socket.HttpStatusCode;

    /// <summary>Opens the connection and completes the hello exchange.</summary>
    public static Task<RealtimeClient> ConnectAsync(RoleHost gateway, User user, params string[] capabilities) =>
        ConnectAsync(gateway, user.Token, DefaultOrigin, capabilities);

    /// <summary>
    /// A client that is slow whenever the test does not receive: nothing reads its socket then, and its system holds back
    /// little, so the gateway soon cannot write any more.
    /// </summary>
    public static Task<RealtimeClient> ConnectSlowAsync(RoleHost gateway, User user) =>
        SayHelloAsync(gateway, user.Token, DefaultOrigin, isSlow: true, []);

    public static Task<RealtimeClient> ConnectAsync(
        RoleHost gateway, string ticket, string origin = DefaultOrigin, params string[] capabilities) =>
        SayHelloAsync(gateway, ticket, origin, isSlow: false, capabilities);

    private static async Task<RealtimeClient> SayHelloAsync(
        RoleHost gateway, string ticket, string origin, bool isSlow, string[] capabilities)
    {
        var client = await OpenAsync(gateway, ticket, origin, isSlow);
        await client.SendAsync("hello", new { client = new { name = "test", version = "1.0.0" }, capabilities });
        var reply = await client.ReceiveAsync();
        // The gateway makes the device reachable first, so a message that is sent just then comes before hello_ok.
        var early = new List<JsonElement>();
        while (reply.GetProperty("type").GetString() is "message.new")
        {
            early.Add(reply);
            reply = await client.ReceiveAsync();
        }

        Assert.Equal("hello_ok", reply.GetProperty("type").GetString());
        early.ForEach(client._early.Enqueue);
        return client;
    }

    public async Task<Guid> SendAsync(string type, object data)
    {
        var id = Cluster.NewId();
        var text = JsonSerializer.Serialize(new { v = 1, type, id, data });
        Contract.Current.CheckClientFrame(type, text);
        await SendTextAsync(text);
        return id;
    }

    public Task SendTextAsync(string text) =>
        _socket.SendAsync(
            Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);

    public Task SendBytesAsync(byte[] bytes, WebSocketMessageType type, bool isEnd = true) =>
        _socket.SendAsync(bytes, type, isEnd, TestContext.Current.CancellationToken);

    public int? CloseCode => (int?)_socket.CloseStatus;

    public async Task<JsonElement> ReceiveAsync(TimeSpan? timeout = null)
    {
        var frame = await TryReceiveAsync(timeout);
        Assert.True(frame is not null, $"The connection was closed: {_socket.CloseStatus}");
        return frame.Value;
    }

    /// <summary>Null when the connection was closed.</summary>
    public async Task<JsonElement?> TryReceiveAsync(TimeSpan? timeout = null) =>
        _early.TryDequeue(out var early) ? early
        : await ReceiveTextAsync(timeout ?? _timeout) is { } text ? JsonDocument.Parse(text).RootElement : null;

    /// <summary>Sends a ping and returns the frames that arrive before its pong: proves that nothing else was sent.</summary>
    public async Task<IReadOnlyList<JsonElement>> DrainAsync()
    {
        var ping = await SendAsync("ping", new { });
        var frames = new List<JsonElement>();
        while (true)
        {
            var frame = await ReceiveAsync();
            if (frame.GetProperty("type").GetString() == "pong" && frame.GetProperty("ref").GetGuid() == ping)
            {
                return frames;
            }

            frames.Add(frame);
        }
    }

    public async Task<int?> WaitForCloseAsync(TimeSpan? timeout = null)
    {
        while (await ReceiveTextAsync(timeout ?? _timeout) is not null)
        {
        }

        return (int?)_socket.CloseStatus;
    }

    public ValueTask DisposeAsync()
    {
        _socket.Dispose();
        _connector?.Dispose();
        return ValueTask.CompletedTask;
    }

    private static async ValueTask<Stream> ConnectSlowlyAsync(
        SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        // Set before connecting, because the window is agreed on then.
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { ReceiveBufferSize = 4096 };
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<string?> ReceiveTextAsync(TimeSpan timeout)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(timeout);
        var buffer = new byte[128 * 1024];
        var length = 0;
        while (true)
        {
            var result = await _socket.ReceiveAsync(buffer.AsMemory(length), deadline.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            length += result.Count;
            if (result.EndOfMessage)
            {
                var text = Encoding.UTF8.GetString(buffer, 0, length);
                Contract.Current.CheckServerFrame(text);
                return text;
            }
        }
    }
}
