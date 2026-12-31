using System.Text.Json;

namespace ChatCore.Realtime.Application;

/// <summary>The data of an <c>activity</c> frame (ActivityData in ws-frames.schema.json).</summary>
internal static class ActivityReport
{
    public const string Type = "activity";

    /// <summary>
    /// Whether the page is visible. Null when the frame has another type, or its data are not as in the contract.
    /// </summary>
    public static bool? Read(string type, JsonElement frame) =>
        type == Type
        && frame.TryGetProperty("data", out var data)
        && data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty("state", out var state)
        && state.ValueKind == JsonValueKind.String
            ? state.GetString() switch
            {
                "visible" => true,
                "hidden" => false,
                _ => null,
            }
            : null;
}
