using System.Text.Json;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// The type <c>system.group_created</c>: one SystemBlock (message.schema.json) with the creator and the title. The
/// client builds the sentence in its own language. The members are not listed: 499 IDs do not fit into 16 KiB (BR-009).
/// </summary>
internal sealed class GroupCreatedMessageHandler : IMessageTypeHandler
{
    public const string TypeName = "system.group_created";

    public string Type => TypeName;

    public PrincipalKinds AllowedCreators => PrincipalKinds.System;

    public bool IsEditable => false;

    public static JsonElement CreateContent(Guid creator, string title) => JsonSerializer.SerializeToElement(
        new[] { new Block("system", "group_created", creator, new Details(title)) }, WireJson.Options);

    public Result<JsonElement> Validate(JsonElement content)
    {
        try
        {
            // Reading and writing it again keeps the known fields only.
            return content.Deserialize<Block[]>(WireJson.Options) is
                [{ Type: "system", Event: "group_created", Data.Title.Length: > 0 }] blocks
                    ? JsonSerializer.SerializeToElement(blocks, WireJson.Options)
                    : Failure.Invalid("/content", "invalid", "The content is one block of the event group_created.");
        }
        catch (JsonException)
        {
            return Failure.Invalid("/content", "invalid", "The content is one block of the event group_created.");
        }
    }

    public string BuildFallback(JsonElement content) =>
        $"The group \"{content[0].GetProperty("data").GetProperty("title").GetString()}\" was created";

    private sealed record Block(string Type, string Event, Guid ActorId, Details Data);

    private sealed record Details(string Title);
}
