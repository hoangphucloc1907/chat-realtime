using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// The types <c>system.member_added</c>, <c>system.member_removed</c> and <c>system.member_left</c>: one SystemBlock
/// (message.schema.json) with who did it and to whom. The client builds the sentence in its own language.
/// </summary>
internal sealed class MemberMessageHandler : IMessageTypeHandler
{
    public const string Added = "system.member_added";
    public const string Removed = "system.member_removed";
    public const string Left = "system.member_left";
    private const string Prefix = "system.";

    private MemberMessageHandler(string type) => Type = type;

    public static IReadOnlyList<MemberMessageHandler> All { get; } = [new(Added), new(Removed), new(Left)];

    public string Type { get; }

    public PrincipalKinds AllowedCreators => PrincipalKinds.System;

    public bool IsEditable => false;

    private string Event => Type[Prefix.Length..];

    /// <param name="type">One of the types above.</param>
    /// <param name="actor">Who did it.</param>
    /// <param name="targets">Whom it is about; null when the actor left.</param>
    public static JsonElement CreateContent(string type, Guid actor, IReadOnlyList<Guid>? targets) =>
        JsonSerializer.SerializeToElement(
            new[] { new Block("system", type[Prefix.Length..], actor, targets) }, WireJson.Options);

    /// <summary>Whom a stored message of these types is about.</summary>
    public static IReadOnlyList<Guid> ReadTargets(JsonElement content) =>
        content.Deserialize<Block[]>(WireJson.Options)![0].TargetIds ?? [];

    public Result<JsonElement> Validate(JsonElement content)
    {
        try
        {
            // Reading and writing it again keeps the known fields only.
            return content.Deserialize<Block[]>(WireJson.Options) is [{ Type: "system" } block]
                && block.Event == Event
                && (Type == Left ? block.TargetIds is null : block.TargetIds is { Count: > 0 })
                    ? JsonSerializer.SerializeToElement(new[] { block }, WireJson.Options)
                    : Invalid();
        }
        catch (JsonException)
        {
            return Invalid();
        }
    }

    // Without names: they belong to Identity, and people change them.
    public string BuildFallback(JsonElement content) => Type switch
    {
        Added when ReadTargets(content).Count is > 1 and var count => $"{count} people were added to the group",
        Added => "A person was added to the group",
        Removed => "A person was removed from the group",
        _ => "A person left the group",
    };

    private Failure Invalid() =>
        Failure.Invalid("/content", "invalid", $"The content is one block of the event {Event}.");

    private sealed record Block(
        string Type,
        string Event,
        Guid ActorId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Guid>? TargetIds);
}
