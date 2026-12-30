using System.Collections.Frozen;
using System.Net.WebSockets;
using System.Threading.Channels;
using ChatCore.Identity.Contracts;

namespace ChatCore.Realtime.Application;

/// <summary>
/// One WebSocket. A single loop writes, because a WebSocket allows one send at a time, and frames wait for it in a queue
/// with a limit in frames and one in bytes: a slow client is disconnected instead of using memory without limit
/// (realtime-protocol §11).
/// </summary>
internal sealed class ClientConnection : IDisposable
{
    // How long the client has to answer the close frame before the connection is cut.
    private static readonly TimeSpan _closeTimeout = TimeSpan.FromSeconds(5);

    // The connection has to be gone within 5 seconds after the session ended, even if the client does not cooperate (QS-014).
    private static readonly TimeSpan _closeTimeoutOfEndedSession = TimeSpan.FromSeconds(2);

    // A frame of the largest size arrives in a few parts. Without a limit, parts without content would cost work and count
    // neither towards the size nor towards the rate.
    private const int MaxParts = 100;

    // Above this share of a limit there is only room for frames that must not be lost.
    private const double ShareForTransient = 0.8;
    private readonly WebSocket _socket;
    private readonly TimeProvider _time;
    private readonly Channel<ReadOnlyMemory<byte>> _queue;
    private readonly CancellationTokenSource _abort;
    private readonly ITimer _deadline;
    private readonly int _maxFrames;
    private readonly int _maxBytes;

    // Guards what is below. Never held while something is sent, so nobody waits for the client.
    private readonly Lock _state = new();

    // What waits in the queue, and the frame that is being sent.
    private int _frames;
    private long _bytes;
    private CloseCode? _closeCode;
    private bool _isCloseCodeFinal; // The close frame is on its way.
    private long _abortAt = long.MaxValue; // A timestamp of _time.
    private bool _isDisposed;

    public ClientConnection(WebSocket socket, ConnectionIdentity identity, Guid id, GatewayOptions options, TimeProvider time)
    {
        (_socket, _time) = (socket, time);
        Identity = identity;
        Id = id;
        _abort = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
        (_maxFrames, _maxBytes) = (options.SendQueueFrames, options.SendQueueBytes);
        _queue = Channel.CreateBounded<ReadOnlyMemory<byte>>(_maxFrames);
        _deadline = time.CreateTimer(
            static state => ((ClientConnection)state!).OnDeadline(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public Guid Id { get; }

    public ConnectionIdentity Identity { get; }

    public CloseCode? ClosedWith => _closeCode;

    /// <summary>What the client has not taken yet, with the frame that is being sent.</summary>
    public (int Frames, long Bytes) Pending
    {
        get
        {
            lock (_state)
            {
                return (_frames, _bytes);
            }
        }
    }

    /// <summary>What both sides understand, since hello (realtime-protocol §4).</summary>
    public IReadOnlySet<string> Capabilities { get; set; } = FrozenSet<string>.Empty;

    private CloseCode DeadlineCode { get; set; }

    /// <summary>Closes the connection with <paramref name="code"/> unless this is called again within the time.</summary>
    public void SetDeadline(TimeSpan time, CloseCode code)
    {
        DeadlineCode = code;
        _deadline.Change(time, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Queues a frame and never waits. False when the connection is closing, or the client was too slow for this frame:
    /// then the connection is closed now, because the client may not miss a frame without knowing.
    /// </summary>
    /// <param name="frame">Must not change afterwards.</param>
    /// <param name="isTransient">
    /// The client can do without it, as with typing and presence. It is left out when the queue is nearly full, and the
    /// connection stays.
    /// </param>
    public bool TrySend(ReadOnlyMemory<byte> frame, bool isTransient = false)
    {
        lock (_state)
        {
            if (_closeCode is not null)
            {
                return false;
            }

            var (frames, bytes) = (_frames + 1, _bytes + frame.Length);
            if (isTransient && (frames > _maxFrames * ShareForTransient || bytes > _maxBytes * ShareForTransient))
            {
                return false;
            }

            if (frames > _maxFrames || bytes > _maxBytes)
            {
                Close(CloseCode.SlowConsumer);
                return false;
            }

            (_frames, _bytes) = (frames, bytes);
            return _queue.Writer.TryWrite(frame); // Has room, because _frames is never less than what is in it.
        }
    }

    /// <summary>
    /// Starts closing. Frames that are already queued are still sent, unless the client is too slow or its session has
    /// ended: then their memory is free at once. The first reason wins, except that the end of the session also counts
    /// while the connection is closing: nothing that waits may be sent any more, and the time left can only get shorter.
    /// The client then sees 4003, unless the close frame is on its way already or it was too slow (4008).
    /// </summary>
    public void Close(CloseCode code)
    {
        lock (_state)
        {
            if (_closeCode is not null && code is not CloseCode.SessionEnded)
            {
                return;
            }

            if (_closeCode is not CloseCode.SlowConsumer && !_isCloseCodeFinal)
            {
                _closeCode = code;
            }

            _queue.Writer.TryComplete();
            if (code is CloseCode.SlowConsumer or CloseCode.SessionEnded)
            {
                // It cannot keep up and will catch up over REST, or it may not see anything any more.
                DiscardQueue();
            }

            AbortAfter(code is CloseCode.SessionEnded ? _closeTimeoutOfEndedSession : _closeTimeout);
        }
    }

    /// <summary>Sends queued frames until the connection closes, then the close frame.</summary>
    public async Task WriteAsync()
    {
        try
        {
            await foreach (var frame in _queue.Reader.ReadAllAsync(_abort.Token))
            {
                try
                {
                    if (_closeCode is CloseCode.SlowConsumer or CloseCode.SessionEnded)
                    {
                        break; // Closed after this frame had left the queue.
                    }

                    await _socket.SendAsync(frame, WebSocketMessageType.Text, endOfMessage: true, _abort.Token);
                }
                finally
                {
                    Release(frame);
                }
            }

            await _socket.CloseOutputAsync(
                (WebSocketCloseStatus)(int)FixCloseCode(), statusDescription: null, _abort.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // The client is gone, or did not take the last frames in time. Reading ends too, because the socket is aborted.
            Close(CloseCode.GoingAway);
            _socket.Abort();
            lock (_state)
            {
                DiscardQueue();
            }
        }
    }

    /// <summary>
    /// Reads one text frame into <paramref name="buffer"/>, which is one byte longer than a frame may be. Null when the connection has ended or a rule was broken; in
    /// both cases the connection is closing.
    /// </summary>
    public async Task<ReadOnlyMemory<byte>?> ReadAsync(Memory<byte> buffer)
    {
        try
        {
            var (length, parts) = (0, 0);
            while (true)
            {
                var part = await _socket.ReceiveAsync(buffer[length..], _abort.Token);
                length += part.Count;
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    Close(CloseCode.Normal);
                    return null;
                }

                if (_closeCode is not null)
                {
                    length = 0; // Only waiting for the close frame of the client.
                }
                else if (part.MessageType != WebSocketMessageType.Text || ++parts > MaxParts)
                {
                    Close(CloseCode.ProtocolViolation);
                }
                else if (length == buffer.Length)
                {
                    Close(CloseCode.TooLarge);
                    length = 0;
                }
                else if (part.EndOfMessage)
                {
                    return buffer[..length];
                }
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            Close(CloseCode.GoingAway);
            return null;
        }
    }

    public void Dispose()
    {
        lock (_state)
        {
            _isDisposed = true;
            _deadline.Dispose();
            _abort.Dispose();
        }
    }

    /// <summary>Call it with the lock. Keeps an earlier end.</summary>
    private void AbortAfter(TimeSpan time)
    {
        var abortAt = _time.GetTimestamp() + (long)(time.TotalSeconds * _time.TimestampFrequency);

        // Other threads close connections too: the timer and the reader of the gateway stream. An exception from a
        // connection that has just ended would stop the whole gateway.
        if (!_isDisposed && abortAt < _abortAt)
        {
            _abortAt = abortAt;
            _abort.CancelAfter(time);
        }
    }

    /// <summary>What the client is told, and so what <see cref="ClosedWith"/> stays from now on.</summary>
    private CloseCode FixCloseCode()
    {
        lock (_state)
        {
            _isCloseCodeFinal = true;
            return _closeCode ?? CloseCode.Normal;
        }
    }

    private void DiscardQueue()
    {
        while (_queue.Reader.TryRead(out var frame))
        {
            Release(frame);
        }
    }

    private void Release(ReadOnlyMemory<byte> frame)
    {
        lock (_state)
        {
            _frames--;
            _bytes -= frame.Length;
        }
    }

    private void OnDeadline() => Close(DeadlineCode);
}
