using System.Text.Json;
using System.Text.Json.Nodes;
using ChatCore.Media.Contracts;
using ChatCore.Platform.Json;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// How a message with a file is stored: the block with the file is always the first one, and has next to the ID what is
/// known about the file (<c>info</c>). So everything that reads a message has it: history, frames and events, without a
/// question to another module. On the wire it is in <c>attachments</c> (message.schema.json).
/// </summary>
internal static class AttachmentBlocks
{
    public const string Type = "attachment";
    public const string IdField = "attachment_id";
    public const string InfoField = "info";

    /// <summary>The block with the file of stored or validated content; null for a message without one.</summary>
    public static JsonElement? Find(JsonElement content) =>
        content.ValueKind == JsonValueKind.Array && content.GetArrayLength() > 0
        && content[0].ValueKind == JsonValueKind.Object
        && content[0].TryGetProperty("type", out var type)
        && type.ValueKind == JsonValueKind.String && type.ValueEquals(Type)
            ? content[0]
            : null;

    public static JsonElement With(JsonElement content, AttachmentInfo info)
    {
        var blocks = JsonArray.Create(content)!;
        blocks[0]![InfoField] = JsonSerializer.SerializeToNode(info, WireJson.Options);
        return blocks.Deserialize<JsonElement>();
    }

    /// <summary>The content and the files as the contract has them.</summary>
    public static (JsonElement? Content, IReadOnlyList<JsonElement> Attachments) Split(JsonElement? content)
    {
        if (content is not { } stored || Find(stored) is not { } block || !block.TryGetProperty(InfoField, out var info))
        {
            return (content, []);
        }

        var blocks = JsonArray.Create(stored)!;
        blocks[0]!.AsObject().Remove(InfoField);
        return (blocks.Deserialize<JsonElement>(), [info]);
    }
}
