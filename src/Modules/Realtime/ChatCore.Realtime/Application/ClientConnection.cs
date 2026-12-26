using System.Collections.Frozen;
using System.Net.WebSockets;
using System.Threading.Channels;
using ChatCore.Identity.Contracts;

namespace ChatCore.Realtime.Application;

/// <summary>
/// One WebSocket. A single loop writes, because a WebSocket allows one send at a time, and frames wait for it in a
/// bounded queue: a slow client is disconnected instead of using memory without limit (realtime-protocol §11).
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
    private readonly WebSocket _socket;
    private readonly Channel<ReadOnlyMemory<byte>> _queue;
    private readonly CancellationTokenSource _abort;
    private readonly ITimer _deadline;
    private readonly Lock _closing = new();
    private CloseCode? _closeCode;
    private bool _isDisposed;

    public ClientConnection(WebSocket socket, ConnectionIdentity identity, Guid id, int queueLength, TimeProvider time)
    {
        _socket = socket;
        Identity = identity;
        Id = id;
        _abort = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
        _queue = Channel.CreateBounded<ReadOnlyMemory<byte>>(
            new BoundedChannelOptions(queueLength) { SingleReader = true });
        _deadline = time.CreateTimer(
            static state => ((ClientConnection)state!).OnDeadline(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public Guid Id { get; }

    public ConnectionIdentity Identity { get; }

    public CloseCode? ClosedWith => _closeCode;

    /// <summary>What both sides understand, since hello (realtime-protocol §4).</summary>
    public IReadOnlySet<string> Capabilities { get; set; } = FrozenSet<string>.Empty;

    private CloseCode DeadlineCode { get; set; }

    /// <summary>Closes the connection with <paramref name="code"/> unless this is called again within the time.</summary>
    public void SetDeadline(TimeSpan time, CloseCode code)
    {
        DeadlineCode = code;
        _deadline.Change(time, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Queues a frame. False when the connection is closing or was too slow and is closed now.</summary>
    public bool TrySend(ReadOnlyMemory<byte> frame)
    {
        if (_queue.Writer.TryWrite(frame))
        {
            return true;
        }

        Close(CloseCode.SlowConsumer);
        return false;
    }

    /// <summary>
    /// Starts closing; the first reason wins. Frames that are already queued are still sent, unless the client is too slow
    /// or its session has ended.
    /// </summary>
    public void Close(CloseCode code)
    {
        lock (_closing)
        {
            if (_closeCode is not null)
            {
                return;
            }

            _closeCode = code;
            _queue.Writer.TryComplete();
            // Other threads close connections too: the timer and the reader of the gateway stream. An exception from a
            // connection that has just ended would stop the whole gateway.
            if (!_isDisposed)
            {
                _abort.CancelAfter(code is CloseCode.SessionEnded ? _closeTimeoutOfEndedSession : _closeTimeout);
            }
        }
    }

    /// <summary>Sends queued frames until the connection closes, then the close frame.</summary>
    public async Task WriteAsync()
    {
        try
        {
            await foreach (var frame in _queue.Reader.ReadAllAsync(_abort.Token))
            {
                if (_closeCode is CloseCode.SlowConsumer or CloseCode.SessionEnded)
                {
                    break; // It cannot keep up and will catch up over REST, or it may not see anything any more.
                }

                await _socket.SendAsync(frame, WebSocketMessageType.Text, endOfMessage: true, _abort.Token);
            }

            await _socket.CloseOutputAsync(
                (WebSocketCloseStatus)(int)(_closeCode ?? CloseCode.Normal), statusDescription: null, _abort.Token);
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // The client is gone. Reading ends too, because the socket is aborted.
            Close(CloseCode.GoingAway);
            _socket.Abort();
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
        lock (_closing)
        {
            _isDisposed = true;
            _deadline.Dispose();
            _abort.Dispose();
        }
    }

    private void OnDeadline() => Close(DeadlineCode);
}
