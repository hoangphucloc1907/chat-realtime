using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// The types <c>system.role_changed</c> and <c>system.owner_transferred</c>: one SystemBlock (message.schema.json) with
/// the owner who did it, the person it is about and, unless it is the ownership, the new role.
/// </summary>
internal sealed class RoleMessageHandler : IMessageTypeHandler
{
    public const string Changed = "system.role_changed";
    public const string Transferred = "system.owner_transferred";
    private const string Prefix = "system.";

    private RoleMessageHandler(string type) => Type = type;

    public static IReadOnlyList<RoleMessageHandler> All { get; } = [new(Changed), new(Transferred)];

    public string Type { get; }

    public PrincipalKinds AllowedCreators => PrincipalKinds.System;

    public bool IsEditable => false;

    private string Event => Type[Prefix.Length..];

    public static string TypeFor(string role) => role == "owner" ? Transferred : Changed;

    /// <param name="actor">The owner at this moment.</param>
    /// <param name="person">Whose role changes.</param>
    /// <param name="role">The new role; <c>owner</c> transfers the ownership.</param>
    public static JsonElement CreateContent(Guid actor, Guid person, string role) => JsonSerializer.SerializeToElement(
        new[]
        {
            new Block(
                "system", TypeFor(role)[Prefix.Length..], actor, [person], role == "owner" ? null : new Details(role)),
        },
        WireJson.Options);

    /// <summary>Whose role a stored message of these types is about. A transfer also changes the role of its sender.</summary>
    public static Guid ReadTarget(JsonElement content) => content.Deserialize<Block[]>(WireJson.Options)![0].TargetIds[0];

    public Result<JsonElement> Validate(JsonElement content)
    {
        try
        {
            // Reading and writing it again keeps the known fields only.
            return content.Deserialize<Block[]>(WireJson.Options) is [{ Type: "system", TargetIds: [_] } block]
                && block.Event == Event
                && (Type == Transferred ? block.Data is null : block.Data?.Role is "admin" or "member")
                    ? JsonSerializer.SerializeToElement(new[] { block }, WireJson.Options)
                    : Invalid();
        }
        catch (JsonException)
        {
            return Invalid();
        }
    }

    // Without names: they belong to Identity, and people change them.
    public string BuildFallback(JsonElement content) =>
        Type == Transferred ? "The ownership of the group was transferred"
        : content.Deserialize<Block[]>(WireJson.Options)![0].Data!.Role == "admin" ? "A person is now an admin of the group"
        : "A person is no longer an admin of the group";

    private Failure Invalid() =>
        Failure.Invalid("/content", "invalid", $"The content is one block of the event {Event}.");

    private sealed record Block(
        string Type,
        string Event,
        Guid ActorId,
        IReadOnlyList<Guid> TargetIds,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Details? Data);

    private sealed record Details(string Role);
}
