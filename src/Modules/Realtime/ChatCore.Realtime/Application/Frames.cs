using System.Text.Json;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Json;

namespace ChatCore.Realtime.Application;

/// <summary>The fields of a client frame that the gateway needs.</summary>
/// <param name="Type">The type.</param>
/// <param name="Id">Chosen by the client; answers refer to it.</param>
/// <param name="Hello">The data of a frame of this type; null when they are not as in the contract.</param>
/// <param name="Receipts">The same for <c>ack_delivered</c> and <c>mark_read</c>.</param>
/// <param name="People">The same for <c>presence_subscribe</c>.</param>
/// <param name="IsVisible">The same for <c>activity</c>.</param>
internal sealed record ClientFrame(
    string Type,
    Guid Id,
    Hello? Hello,
    IReadOnlyList<ReceiptReport>? Receipts,
    IReadOnlyList<Guid>? People,
    bool? IsVisible);

/// <summary>Reads and writes the envelope of chatcore.v1 (realtime-protocol §3).</summary>
internal static class Frames
{
    private const int Version = 1;

    /// <summary>Returns false when the text is not a JSON object; the frame is null when the envelope is incomplete.</summary>
    public static bool TryRead(ReadOnlyMemory<byte> text, out ClientFrame? frame)
    {
        frame = null;
        try
        {
            using var document = JsonDocument.Parse(
                text, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("v", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var number)
                && number == Version
                && root.TryGetProperty("type", out var type)
                && type.ValueKind == JsonValueKind.String
                && root.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String
                && id.TryGetGuid(out var frameId))
            {
                var name = type.GetString()!;
                frame = new ClientFrame(
                    name,
                    frameId,
                    name == "hello" ? Hello.Read(root) : null,
                    ReceiptReport.Read(name, root),
                    PresenceList.Read(name, root),
                    ActivityReport.Read(name, root));
            }

            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string with half of a surrogate pair.
            return false;
        }
    }

    public static ReadOnlyMemory<byte> Write(string type, object data, TimeProvider time, Guid? answerTo = null) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                V = Version,
                Type = type,
                Id = UuidV7.Create(time),
                Ts = time.GetUtcNow().UtcDateTime,
                Ref = answerTo,
                Data = data,
            },
            WireJson.Options);
}
