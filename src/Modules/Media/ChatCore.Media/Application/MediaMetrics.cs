using System.Diagnostics.Metrics;

namespace ChatCore.Media.Application;

internal sealed class MediaMetrics(IMeterFactory meters)
{
    private readonly Counter<long> _uploads =
        meters.Create("ChatCore.Media").CreateCounter<long>("chat_media_uploads_total");

    private readonly Histogram<double> _processing =
        meters.Create("ChatCore.Media").CreateHistogram<double>("chat_media_processing_seconds", unit: "s");

    private readonly Counter<long> _deleted =
        meters.Create("ChatCore.Media").CreateCounter<long>("chat_media_unattached_deleted_total");

    private readonly Counter<long> _unknownFields =
        meters.Create("ChatCore.Media").CreateCounter<long>("chat_api_unknown_fields_total");

    /// <param name="result"><c>requested</c>, <c>refused</c>, <c>uploaded</c> or <c>rejected</c>.</param>
    public void CountUpload(string result) => _uploads.Add(1, new KeyValuePair<string, object?>("result", result));

    /// <param name="result"><c>ready</c> or the reason why the file was refused.</param>
    /// <param name="duration">Of the last attempt.</param>
    public void CountProcessed(string result, TimeSpan duration) =>
        _processing.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("result", result));

    public void CountDeleted(int count) => _deleted.Add(count);

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }
}
