using System.Text.Json;

namespace ChatCore.Realtime.Application;

/// <summary>The data of a <c>presence_subscribe</c> frame (PresenceSubscribeData in ws-frames.schema.json).</summary>
internal static class PresenceList
{
    public const string SubscribeType = "presence_subscribe";

    /// <summary>
    /// Null when the frame has another type, or its data are not as in the contract, apart from the number of people: a
    /// longer list is cut off (realtime-protocol §12).
    /// </summary>
    public static IReadOnlyList<Guid>? Read(string type, JsonElement frame)
    {
        if (type != SubscribeType
            || !frame.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("user_ids", out var items)
            || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var people = new List<Guid>(items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var person))
            {
                return null;
            }

            people.Add(person);
        }

        return people;
    }
}
