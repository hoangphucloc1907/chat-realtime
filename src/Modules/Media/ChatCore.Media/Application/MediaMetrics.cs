using System.Diagnostics.Metrics;

namespace ChatCore.Media.Application;

internal sealed class MediaMetrics(IMeterFactory meters)
{
    private readonly Counter<long> _uploads =
        meters.Create("ChatCore.Media").CreateCounter<long>("chat_media_uploads_total");

    private readonly Counter<long> _unknownFields =
        meters.Create("ChatCore.Media").CreateCounter<long>("chat_api_unknown_fields_total");

    /// <param name="result"><c>requested</c>, <c>refused</c>, <c>uploaded</c> or <c>rejected</c>.</param>
    public void CountUpload(string result) => _uploads.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }
}
