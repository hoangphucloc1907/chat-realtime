namespace ChatCore.Platform.RateLimiting;

/// <summary>
/// The same token buckets in the memory of this process, for the time Valkey is away (OQ-019). With several processes a
/// client gets the limit once per process.
/// </summary>
internal sealed class LocalRateLimiter(RateLimitOptions options, TimeProvider time)
{
    /// <summary>
    /// About 20 MB. Beyond it, buckets are dropped rather than clients refused: this limiter exists to keep the service
    /// usable during an outage.
    /// </summary>
    public const int MaxBuckets = 100_000;

    private readonly Dictionary<RateLimitKey, Bucket> _buckets = [];
    private readonly Lock _lock = new();

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _buckets.Count;
            }
        }
    }

    public RateLimitDecision Acquire(IReadOnlyList<RateLimitKey> keys)
    {
        lock (_lock)
        {
            var now = time.GetTimestamp();
            var decision = default(RateLimitDecision);
            Span<double> tokens = stackalloc double[keys.Count];
            for (var index = 0; index < keys.Count; index++)
            {
                var limit = options.For(keys[index].Scope);
                tokens[index] = CountTokens(keys[index], limit, now);
                var wait = TimeSpan.FromSeconds((1 - tokens[index]) * limit.Seconds / limit.Permits);
                if (tokens[index] < 1 && wait > decision.RetryAfter)
                {
                    decision = new RateLimitDecision(keys[index].Scope, wait);
                }
            }

            if (decision.IsAllowed)
            {
                MakeRoom(now);
                for (var index = 0; index < keys.Count; index++)
                {
                    _buckets[keys[index]] = new Bucket(tokens[index] - 1, now);
                }
            }

            return decision;
        }
    }

    public void Return(RateLimitKey key)
    {
        lock (_lock)
        {
            if (_buckets.TryGetValue(key, out var bucket))
            {
                _buckets[key] = bucket with { Tokens = bucket.Tokens + 1 };
            }
        }
    }

    private double CountTokens(RateLimitKey key, RateLimit limit, long now) =>
        _buckets.TryGetValue(key, out var bucket)
            ? Math.Min(
                limit.Permits,
                bucket.Tokens + (time.GetElapsedTime(bucket.At, now).TotalSeconds * limit.Permits / limit.Seconds))
            : limit.Permits;

    private void MakeRoom(long now)
    {
        // A request adds a few buckets at most.
        if (_buckets.Count < MaxBuckets - 10)
        {
            return;
        }

        foreach (var (key, _) in _buckets)
        {
            // Removing during the enumeration is allowed. A full bucket is the same as none.
            var limit = options.For(key.Scope);
            if (CountTokens(key, limit, now) >= limit.Permits)
            {
                _buckets.Remove(key);
            }
        }

        if (_buckets.Count > MaxBuckets / 2)
        {
            _buckets.Clear();
        }
    }

    private readonly record struct Bucket(double Tokens, long At);
}
