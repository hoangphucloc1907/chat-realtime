using System.Net.WebSockets;
using ChatCore.Identity.Contracts;
using ChatCore.Realtime.Application;

namespace ChatCore.IntegrationTests;

/// <summary>
/// The queue of a connection: its limits, which frames may be lost, and what happens to those that wait when the
/// connection closes (realtime-protocol §11, §13).
/// </summary>
public sealed class ClientConnectionTests
{
    private const int MaxFrames = 10;
    private const int MaxBytes = 1_000;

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
        using var connection = Connect(socket);
        var writing = connection.WriteAsync();
        Fill(connection, frames: 3, size: 1);
        Assert.True(await socket.FirstSendStartedAsync());

        connection.Close((CloseCode)code);
        socket.Continue();
        await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(expectedFrames, socket.Sent);
        Assert.Equal(code, (int?)socket.CloseStatus);
        Assert.Equal((0, 0), connection.Pending);
    }

    /// <summary>The frame that is being sent counts as well, so it makes no difference whether the writer has begun.</summary>
    [Theory]
    [InlineData(MaxFrames, 1, 0)] // The limit in frames alone.
    [InlineData(4, 250, 1)] // The limit in bytes alone, one byte above.
    [InlineData(1, MaxBytes, 1)] // One large frame.
    public async Task Queue_takes_exactly_its_limit_and_the_next_frame_closes_with_4008(int frames, int size, int nextSize)
    {
        using var socket = new SlowSocket();
        using var connection = Connect(socket);
        var writing = connection.WriteAsync();
        Fill(connection, frames, size);
        Assert.True(await socket.FirstSendStartedAsync());
        Assert.Equal((frames, frames * size), connection.Pending);
        Assert.Null(connection.ClosedWith);

        Assert.False(connection.TrySend(new byte[nextSize]));

        Assert.Equal(CloseCode.SlowConsumer, connection.ClosedWith);
        Assert.Equal((1, size), connection.Pending); // The queue is free at once; one frame is on its way.
        Assert.False(connection.TrySend(new byte[1]));
        socket.Continue();
        await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, socket.Sent);
        Assert.Equal(4008, (int?)socket.CloseStatus);
        Assert.Equal((0, 0), connection.Pending);
    }

    [Fact]
    public void Frame_that_is_larger_than_what_is_left_closes_although_few_frames_wait()
    {
        using var socket = new SlowSocket();
        using var connection = Connect(socket);
        Fill(connection, frames: 2, size: 100);

        Assert.False(connection.TrySend(new byte[801]));

        Assert.Equal(CloseCode.SlowConsumer, connection.ClosedWith);
        Assert.Equal((0, 0), connection.Pending);
    }

    [Theory]
    [InlineData(7, 1, 1, true)] // With it exactly 80% of the frames.
    [InlineData(8, 1, 1, false)]
    [InlineData(1, 700, 100, true)] // With it exactly 80% of the bytes.
    [InlineData(1, 700, 101, false)]
    [InlineData(MaxFrames, 1, 1, false)]
    [InlineData(1, MaxBytes, 1, false)]
    public void Transient_frame_is_left_out_above_80_percent_and_the_connection_stays(
        int waiting, int size, int transientSize, bool isQueued)
    {
        using var socket = new SlowSocket();
        using var connection = Connect(socket);
        Fill(connection, waiting, size);
        var before = connection.Pending;

        Assert.Equal(isQueued, connection.TrySend(new byte[transientSize], isTransient: true));

        Assert.Null(connection.ClosedWith);
        Assert.Equal(isQueued ? (before.Frames + 1, before.Bytes + transientSize) : before, connection.Pending);
    }

    [Fact]
    public void Between_80_percent_and_the_limit_there_is_room_for_frames_that_must_arrive()
    {
        using var socket = new SlowSocket();
        using var connection = Connect(socket);
        Fill(connection, frames: 8, size: 1);

        Assert.False(connection.TrySend(new byte[1], isTransient: true));
        Assert.True(connection.TrySend(new byte[1]));
        Assert.True(connection.TrySend(new byte[1]));

        Assert.Equal((10, 10), connection.Pending);
    }

    [Fact]
    public async Task Count_stays_right_while_several_threads_send_and_the_writer_drains()
    {
        using var socket = new SlowSocket();
        socket.Continue(int.MaxValue);
        using var connection = Connect(socket);
        var writing = connection.WriteAsync();
        var (accepted, highest) = (0, (Frames: 0, Bytes: 0L));
        var senders = Enumerable.Range(1, 8).Select(sender => Task.Run(() =>
        {
            for (var frame = 0; frame < 20_000; frame++)
            {
                // Transient, so that a full queue does not end the test.
                if (connection.TrySend(new byte[sender * 20], isTransient: true))
                {
                    Interlocked.Increment(ref accepted);
                }

                var (frames, bytes) = connection.Pending;
                Assert.True(frames is >= 0 and <= 8 && bytes is >= 0 and <= 800, $"{frames} frames, {bytes} bytes");
            }
        }));
        await Task.WhenAll(senders);

        connection.Close(CloseCode.Normal);
        await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal((0, 0), connection.Pending);
        Assert.Equal(accepted, socket.Sent);
        Assert.True(accepted > 100, $"Only {accepted} frames were sent, so the test proves little");
    }

    [Theory]
    [InlineData(4003)]
    [InlineData(1001)]
    public async Task Queue_that_is_full_at_the_moment_of_another_close_leaves_one_reason_and_nothing_behind(int code)
    {
        var reasons = new List<CloseCode?>();
        for (var round = 0; round < 500; round++)
        {
            using var socket = new SlowSocket();
            using var connection = Connect(socket);
            var writing = connection.WriteAsync();
            Fill(connection, MaxFrames, size: 1);
            using var start = new Barrier(3);
            Action[] actions =
            [
                () => connection.TrySend(new byte[1]), () => connection.Close((CloseCode)code), () => socket.Continue(),
            ];
            await Task.WhenAll(actions.Select(action => Task.Run(
                () =>
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    action();
                },
                TestContext.Current.CancellationToken)));
            await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            reasons.Add(connection.ClosedWith);
            Assert.Equal((int?)connection.ClosedWith, (int?)socket.CloseStatus);
            Assert.Equal((0, 0), connection.Pending);
        }

        Assert.All(reasons, reason => Assert.Contains(reason, (CloseCode?[])[CloseCode.SlowConsumer, (CloseCode)code]));
    }

    [Fact]
    public async Task Client_that_disappears_leaves_nothing_in_the_queue()
    {
        using var socket = new SlowSocket { IsGone = true };
        using var connection = Connect(socket);
        Fill(connection, frames: 5, size: 10);

        await connection.WriteAsync();

        Assert.True(socket.IsAborted);
        Assert.Equal(CloseCode.GoingAway, connection.ClosedWith);
        Assert.Equal((0, 0), connection.Pending);
    }

    private static ClientConnection Connect(WebSocket socket) => new(
        socket,
        new ConnectionIdentity(Cluster.NewId(), Cluster.NewId(), Cluster.NewId(), Cluster.NewId(), DateTimeOffset.MaxValue),
        Cluster.NewId(),
        new GatewayOptions { SendQueueFrames = MaxFrames, SendQueueBytes = MaxBytes },
        TimeProvider.System);

    private static void Fill(ClientConnection connection, int frames, int size)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            Assert.True(connection.TrySend(new byte[size]));
        }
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

        public bool IsGone { get; init; }

        public bool IsAborted { get; private set; }

        public void Continue(int frames = 100) => _allowed.Release(frames);

        public override async Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (IsGone)
            {
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
            }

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

        public override void Abort() => IsAborted = true;

        public override void Dispose()
        {
            _started.Dispose();
            _allowed.Dispose();
        }
    }
}
