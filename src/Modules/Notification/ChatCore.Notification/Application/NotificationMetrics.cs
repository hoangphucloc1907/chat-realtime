using System.Diagnostics.Metrics;

namespace ChatCore.Notification.Application;

internal sealed class NotificationMetrics(IMeterFactory meters)
{
    private readonly Counter<long> _unknownFields =
        meters.Create("ChatCore.Notification").CreateCounter<long>("chat_api_unknown_fields_total");

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }
}
