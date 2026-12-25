using System.Diagnostics.Metrics;
using System.Text.Json;

namespace ChatCore.Platform.RateLimiting;

internal sealed class RateLimitMetrics
{
    private readonly Counter<long> _rejected;
    private readonly Counter<long> _fallbacks;

    public RateLimitMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("ChatCore.RateLimiting");
        _rejected = meter.CreateCounter<long>("chat_ratelimit_rejected_total");
        _fallbacks = meter.CreateCounter<long>("chat_ratelimit_fallback_total");
    }

    public void CountRejected(RateLimitScope scope) => _rejected.Add(
        1, new KeyValuePair<string, object?>("scope", JsonNamingPolicy.SnakeCaseLower.ConvertName(scope.ToString())));

    /// <summary>A decision without Valkey.</summary>
    public void CountFallback() => _fallbacks.Add(1);
}
