using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>The envelope of a frame from the server (realtime-protocol §3).</summary>
internal static class RealtimeFrame
{
    public static byte[] Create(TimeProvider time, string type, object data) => JsonSerializer.SerializeToUtf8Bytes(
        new Envelope(1, type, UuidV7.Create(time), time.GetUtcNow().UtcDateTime, Activity.Current?.Id, data),
        WireJson.Options);

    private sealed record Envelope(
        int V,
        string Type,
        Guid Id,
        DateTime Ts,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Traceparent,
        object Data);
}
