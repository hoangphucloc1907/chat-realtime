namespace ChatCore.Realtime.Application;

internal enum FrameDecision
{
    Allowed,

    /// <summary>Not handled, and the client is told.</summary>
    Refused,

    /// <summary>Not handled. The client was told a moment ago.</summary>
    RefusedSilently,

    /// <summary>The client goes on although it was told; the connection ends.</summary>
    Abusive,
}

/// <summary>
/// How many frames one client may send (BR-025, realtime-protocol §12): a token bucket in the memory of the gateway,
/// because a connection belongs to one gateway. Used by the one loop that reads the connection.
/// </summary>
internal sealed class FrameLimiter(TimeProvider time)
{
    public const int PerSecond = 20;
    public const int Burst = 40;

    /// <summary>How long a client may go on after the first refused frame.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Assumption: without a refused frame for this long, the client has slowed down, and the next refused one begins
    /// anew. The bucket lets some frames through even while the client sends far too many, so an allowed frame says nothing.
    /// </summary>
    public static readonly TimeSpan Calm = TimeSpan.FromSeconds(2);

    /// <summary>When a refused frame may be sent again: by then the bucket has a token.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1.0 / PerSecond);

    // An answer to every refused frame would give a flood back to the client, or to our own send queue.
    private static readonly TimeSpan _pauseBetweenAnswers = TimeSpan.FromSeconds(1);
    private double _tokens = Burst;
    private long _filledAt = time.GetTimestamp();
    private long? _firstRefusal;
    private long _lastRefusal;
    private long? _lastAnswer;

    public FrameDecision Count()
    {
        var now = time.GetTimestamp();
        _tokens = Math.Min(Burst, _tokens + (time.GetElapsedTime(_filledAt, now).TotalSeconds * PerSecond));
        _filledAt = now;
        if (_tokens >= 1)
        {
            _tokens--;
            return FrameDecision.Allowed;
        }

        if (_firstRefusal is null || time.GetElapsedTime(_lastRefusal, now) > Calm)
        {
            _firstRefusal = now;
        }

        _lastRefusal = now;
        if (time.GetElapsedTime(_firstRefusal.Value, now) >= Patience)
        {
            return FrameDecision.Abusive;
        }

        if (_lastAnswer is { } answered && time.GetElapsedTime(answered, now) < _pauseBetweenAnswers)
        {
            return FrameDecision.RefusedSilently;
        }

        _lastAnswer = now;
        return FrameDecision.Refused;
    }
}
