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

    /// <summary>
    /// The end of the session counts more than the reason for which the connection was closing already. Only a slow client
    /// keeps its 4008: its queue is empty anyway, and it is counted by that code.
    /// </summary>
    [Theory]
    [InlineData(1000, 4003)]
    [InlineData(1001, 4003)]
    [InlineData(4002, 4003)]
    [InlineData(4008, 4008)]
    public async Task Session_that_ends_while_the_connection_is_closing_stops_the_frames_that_wait(int first, int expected)
    {
        using var socket = new SlowSocket();
        using var connection = Connect(socket);
        var writing = connection.WriteAsync();
        Fill(connection, frames: 3, size: 1);
        Assert.True(await socket.FirstSendStartedAsync());
        connection.Close((CloseCode)first);

        connection.Close(CloseCode.SessionEnded);

        Assert.Equal((1, 1), connection.Pending); // The memory is free at once; one frame is on its way.
        connection.Close((CloseCode)first); // A later reason changes nothing any more.
        socket.Continue();
        await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, socket.Sent);
        Assert.Equal(expected, (int?)socket.CloseStatus);
        Assert.Equal(expected, (int?)connection.ClosedWith);
        Assert.Equal((0, 0), connection.Pending);
    }

    [Theory]
    [InlineData(1001, 0, 2_000)] // 2 s instead of 5 s.
    [InlineData(4002, 1_000, 3_000)]
    [InlineData(4008, 1_000, 3_000)]
    [InlineData(1001, 4_000, 5_000)] // Only 1 s was left, and it stays 1 s.
    [InlineData(4003, 1_000, 2_000)] // The same end of the session again does not start the time again.
    public async Task Session_that_ends_while_the_connection_is_closing_never_lengthens_the_time_left(
        int first, int endsAfterMs, int cutAfterMs)
    {
        var clock = new Clock();
        using var socket = new SlowSocket();
        using var connection = Connect(socket, clock);
        var writing = connection.WriteAsync();
        Fill(connection, frames: 3, size: 1);
        Assert.True(await socket.FirstSendStartedAsync());
        connection.Close((CloseCode)first);
        clock.Advance(TimeSpan.FromMilliseconds(endsAfterMs));

        connection.Close(CloseCode.SessionEnded);

        clock.Advance(TimeSpan.FromMilliseconds(cutAfterMs - endsAfterMs - 1));
        Assert.False(socket.IsSendCancelled);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(socket.IsSendCancelled);
        await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(socket.IsAborted);
        Assert.Equal(0, socket.Sent);
        Assert.Equal((0, 0), connection.Pending);
    }

    [Fact]
    public async Task Session_that_ends_after_the_close_frame_shortens_the_time_but_not_what_the_client_was_told()
    {
        var clock = new Clock();
        using var socket = new SlowSocket();
        using var connection = Connect(socket, clock);
        socket.OnClosing = () => connection.Close(CloseCode.SessionEnded);
        connection.Close(CloseCode.GoingAway);

        await connection.WriteAsync();

        Assert.Equal(1001, (int?)socket.CloseStatus);
        Assert.Equal(CloseCode.GoingAway, connection.ClosedWith); // As in the metrics.
        Assert.False(socket.IsCloseCancelled);
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(socket.IsCloseCancelled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1001)]
    [InlineData(4002)]
    public void Session_that_ends_after_the_connection_is_gone_throws_nothing_and_frees_the_queue(int? first)
    {
        using var socket = new SlowSocket();
        var connection = Connect(socket);
        Fill(connection, frames: 3, size: 1);
        if (first is { } code)
        {
            connection.Close((CloseCode)code);
        }

        connection.Dispose();

        connection.Close(CloseCode.SessionEnded);

        Assert.Equal((0, 0), connection.Pending);
    }

    [Fact]
    public async Task Session_that_ends_at_the_moment_of_another_close_leaves_the_code_that_the_client_sees()
    {
        for (var round = 0; round < 500; round++)
        {
            using var socket = new SlowSocket();
            using var connection = Connect(socket);
            var writing = connection.WriteAsync();
            Fill(connection, MaxFrames, size: 1);
            using var start = new Barrier(3);
            Action[] actions =
            [
                () => connection.Close(CloseCode.GoingAway),
                () => connection.Close(CloseCode.SessionEnded),
                () => socket.Continue(),
            ];
            await Task.WhenAll(actions.Select(action => Task.Run(
                () =>
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    action();
                },
                TestContext.Current.CancellationToken)));
            await writing.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal((int?)connection.ClosedWith, (int?)socket.CloseStatus);
            Assert.Equal((0, 0), connection.Pending);
        }
    }

    /// <summary>
    /// The gateway asks about these sessions. One round closes connections with 1001 and then asks, so without the closing
    /// ones it would not find out that the session of such a connection has ended.
    /// </summary>
    [Fact]
    public void Session_of_a_closing_connection_is_still_checked_and_its_end_reaches_the_connection()
    {
        var connections = new LocalConnections();
        using var socket = new SlowSocket();
        using var connection = Connect(socket);
        using var refused = Connect(socket, session: Guid.Empty); // Its ticket was wrong, so it has no session.
        connections.Track(connection);
        connections.Track(refused);
        connections.ReconnectAll();
        Assert.Equal(CloseCode.GoingAway, connection.ClosedWith);

        Assert.Equal([connection.Identity.SessionId], connections.Sessions());
        connections.CloseSession(connection.Identity.SessionId);

        Assert.Equal(CloseCode.SessionEnded, connection.ClosedWith);
        Assert.Empty(connections.Sessions());
    }

    private static ClientConnection Connect(WebSocket socket, TimeProvider? time = null, Guid? session = null) => new(
        socket,
        new ConnectionIdentity(
            Cluster.NewId(), session ?? Cluster.NewId(), Cluster.NewId(), Cluster.NewId(), DateTimeOffset.MaxValue),
        Cluster.NewId(),
        new GatewayOptions { SendQueueFrames = MaxFrames, SendQueueBytes = MaxBytes },
        time ?? TimeProvider.System);

    private static void Fill(ClientConnection connection, int frames, int size)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            Assert.True(connection.TrySend(new byte[size]));
        }
    }

    /// <summary>Stands still until the test moves it; timers that are due then run before Advance returns.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private TimeSpan _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now.Ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan time)
        {
            _now += time;
            foreach (var timer in _timers)
            {
                timer.RunIfDue();
            }
        }

        private sealed class Timer(Clock clock, Action callback) : ITimer
        {
            private TimeSpan? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock._now + dueTime;
                return true;
            }

            public void RunIfDue()
            {
                if (_due <= clock._now)
                {
                    _due = null;
                    callback();
                }
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>A client that takes nothing until the test lets it.</summary>
    private sealed class SlowSocket : WebSocket
    {
        private readonly SemaphoreSlim _started = new(0);
        private readonly SemaphoreSlim _allowed = new(0);
        private WebSocketCloseStatus? _closeStatus;
        private CancellationToken _sending;
        private CancellationToken _closing;

        public Task<bool> FirstSendStartedAsync() =>
            _started.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        public int Sent { get; private set; }

        public override WebSocketCloseStatus? CloseStatus => _closeStatus;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => WebSocketState.Open;

        public override string? SubProtocol => null;

        public bool IsGone { get; init; }

        public bool IsAborted { get; private set; }

        public bool IsSendCancelled => _sending.IsCancellationRequested;

        public bool IsCloseCancelled => _closing.IsCancellationRequested;

        /// <summary>Runs while the close frame is being sent.</summary>
        public Action? OnClosing { get; set; }

        public void Continue(int frames = 100) => _allowed.Release(frames);

        public override async Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            if (IsGone)
            {
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
            }

            _sending = cancellationToken;
            _started.Release();
            await _allowed.WaitAsync(cancellationToken);
            Sent++;
        }

        public override Task CloseOutputAsync(
            WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _closeStatus = closeStatus;
            _closing = cancellationToken;
            OnClosing?.Invoke();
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
