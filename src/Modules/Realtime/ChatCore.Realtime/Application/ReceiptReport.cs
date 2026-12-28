using System.Text.Json;
using ChatCore.Platform.Realtime;

namespace ChatCore.Realtime.Application;

/// <summary>One conversation of an <c>ack_delivered</c> or <c>mark_read</c> frame.</summary>
internal sealed record ReceiptReport(Guid ConversationId, long? DeliveredSeq, long? ReadSeq)
{
    public const string DeliveredType = "ack_delivered";
    public const string ReadType = "mark_read";
    private const int MaxItems = 50;

    /// <summary>
    /// Null when the frame has another type, or its data are not as in the contract (AckDeliveredData and MarkReadData in
    /// ws-frames.schema.json). One wrong item refuses the whole frame, so that a client notices its mistake.
    /// </summary>
    public static IReadOnlyList<ReceiptReport>? Read(string type, JsonElement frame)
    {
        if (type is not (DeliveredType or ReadType)
            || !frame.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (type == ReadType)
        {
            return ReadItem(data) is { } read ? [new ReceiptReport(read.Conversation, null, read.Seq)] : null;
        }

        if (!data.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array
            || items.GetArrayLength() is 0 or > MaxItems)
        {
            return null;
        }

        var reports = new List<ReceiptReport>(items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (ReadItem(item) is not { } delivered)
            {
                return null;
            }

            reports.Add(new ReceiptReport(delivered.Conversation, delivered.Seq, null));
        }

        return reports;
    }

    private static (Guid Conversation, long Seq)? ReadItem(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty("conversation_id", out var id)
        && id.ValueKind == JsonValueKind.String
        && id.TryGetGuid(out var conversation)
        && item.TryGetProperty("seq", out var number)
        && number.ValueKind == JsonValueKind.Number
        && number.TryGetInt64(out var seq)
        && seq is >= 0 and <= ReceiptCommands.MaxSeq
            ? (conversation, seq)
            : null;
}
