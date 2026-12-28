using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ChatCore.IntegrationTests;

/// <summary>A minimal chatcore.v1 client (realtime-protocol §2–§6).</summary>
public sealed class RealtimeClient : IAsyncDisposable
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);
    private readonly ClientWebSocket _socket = new();

    /// <summary>What the test hosts allow, unless a test says otherwise.</summary>
    public const string DefaultOrigin = "http://localhost";

    public static async Task<RealtimeClient> OpenAsync(
        RoleHost gateway, string ticket, string? origin = DefaultOrigin)
    {
        var client = new RealtimeClient();
        client._socket.Options.AddSubProtocol("chatcore.v1");
        client._socket.Options.CollectHttpResponseDetails = true;
        if (origin is not null)
        {
            client._socket.Options.SetRequestHeader("Origin", origin);
        }

        try
        {
            await client._socket.ConnectAsync(
                new Uri($"{gateway.RealtimeUrl}?ticket={ticket}"), TestContext.Current.CancellationToken);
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

    public static async Task<RealtimeClient> ConnectAsync(
        RoleHost gateway, string ticket, string origin = DefaultOrigin, params string[] capabilities)
    {
        var client = await OpenAsync(gateway, ticket, origin);
        await client.SendAsync("hello", new { client = new { name = "test", version = "1.0.0" }, capabilities });
        var reply = await client.ReceiveAsync();
        Assert.Equal("hello_ok", reply.GetProperty("type").GetString());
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
        await ReceiveTextAsync(timeout ?? _timeout) is { } text ? JsonDocument.Parse(text).RootElement : null;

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
        return ValueTask.CompletedTask;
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
