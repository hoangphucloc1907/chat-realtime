using System.Diagnostics.Metrics;

namespace ChatCore.Platform.Telemetry;

public static class LatencyBuckets
{
    /// <summary>
    /// For histograms in seconds. The default buckets of OpenTelemetry are 0, 5, 10… and hide everything below 5 s; these
    /// contain the targets of 0.15 s and 0.3 s (SLO-02, SLO-03).
    /// </summary>
    public static InstrumentAdvice<double> Advice { get; } = new()
    {
        HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.15, 0.2, 0.3, 0.5, 1, 2.5, 5, 10],
    };
}
