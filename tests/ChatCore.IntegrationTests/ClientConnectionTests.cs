using System.Net.WebSockets;
using ChatCore.Identity.Contracts;
using ChatCore.Realtime.Application;

namespace ChatCore.IntegrationTests;

/// <summary>What happens to frames that wait for the client when the connection closes (realtime-protocol §13).</summary>
public sealed class ClientConnectionTests
{
    /// <summary>
    /// The first frame is on its way and cannot be taken back. The others are not sent when the session has ended; for
    /// any other normal reason to close they are, which also proves that they were really waiting.
    /// </summary>
    [Theory]
    [InlineData(4003, 1)]
    [InlineData(4002, 3)]
    public async Task Frames_that_wait_when_the_session_ends_are_not_sent_any_more(int code, int expectedFrames)
    {
        using var socket = new SlowSocket();
        using var connection = new ClientConnection(
            socket,
            new ConnectionIdentity(Cluster.NewId(), Cluster.NewId(), Cluster.NewId(), Cluster.NewId(), DateTimeOffset.MaxValue),
            Cluster.NewId(),
            queueLength: 10,
            TimeProvider.System);
        var writing = connection.WriteAsync();
        for (var frame = 0; frame < 3; frame++)
        {
            Assert.True(connection.TrySend(new byte[] { (byte)frame }));
        }

        Assert.True(await socket.FirstSendStartedAsync());

        connection.Close((CloseCode)code);
        socket.Continue();
        await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(expectedFrames, socket.Sent);
        Assert.Equal(code, (int?)socket.CloseStatus);
    }

    /// <summary>A client that takes nothing until the test lets it.</summary>
    private sealed class SlowSocket : WebSocket
    {
        private readonly SemaphoreSlim _started = new(0);
        private readonly SemaphoreSlim _allowed = new(0);
        private WebSocketCloseStatus? _closeStatus;

        public Task<bool> FirstSendStartedAsync() =>
            _started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        public int Sent { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => _closeStatus;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => WebSocketState.Open;

        public override string? SubProtocol => null;

        public void Continue() => _allowed.Release(100);

        public override async Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            _started.Release();
            await _allowed.WaitAsync(cancellationToken);
            Sent++;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _closeStatus = closeStatus;
            return Task.CompletedTask;
        }

        public override Task CloseAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            CloseOutputAsync(closeStatus, statusDescription, cancellationToken);

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken) => throw new NotSupportedException();

        public override void Abort()
        {
        }

        public override void Dispose()
        {
            _started.Dispose();
            _allowed.Dispose();
        }
    }
}
