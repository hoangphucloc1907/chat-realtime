using System.Text.Json;
using ChatCore.Messaging.Domain;
using Npgsql;

namespace ChatCore.Messaging.Infrastructure;

internal static class MessageRow
{
    /// <summary>
    /// Reads the columns id, seq, mod_seq, sender_id, client_msg_id, type, content, fallback, metadata, created_at,
    /// edited_at, deleted_at, in this order.
    /// </summary>
    public static Message Read(NpgsqlDataReader row, Guid conversationId, int firstColumn = 0)
    {
        return new Message(
            row.GetGuid(firstColumn),
            conversationId,
            row.GetInt64(firstColumn + 1),
            row.GetInt64(firstColumn + 2),
            row.GetGuid(firstColumn + 3),
            row.IsDBNull(firstColumn + 4) ? null : row.GetGuid(firstColumn + 4),
            row.GetString(firstColumn + 5),
            row.IsDBNull(firstColumn + 6) ? null : ParseJson(row.GetString(firstColumn + 6)),
            row.IsDBNull(firstColumn + 7) ? null : row.GetString(firstColumn + 7),
            ParseJson(row.GetString(firstColumn + 8)),
            new DateTimeOffset(row.GetDateTime(firstColumn + 9)),
            ReadTime(firstColumn + 10),
            ReadTime(firstColumn + 11));

        DateTimeOffset? ReadTime(int column) =>
            row.IsDBNull(column) ? null : new DateTimeOffset(row.GetDateTime(column));
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
