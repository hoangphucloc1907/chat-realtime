using System.Globalization;

namespace ChatCore.Platform.Events;

/// <summary>
/// A name of the form <c>chatcore.{context}.{entity}.{action}.v{n}</c> (ADR-0014 §7). Stream, source and schema follow
/// from it, so an event cannot end up on the wrong stream.
/// </summary>
public sealed class EventType
{
    private const string SchemaBase = "https://schemas.chat-core.local/events.schema.json#/$defs/";

    private EventType(string name, string[] parts)
    {
        Name = name;
        Context = parts[1];
        Entity = parts[2];
        // message.email_verified.v1 -> MessageEmailVerifiedV1
        DataSchema = SchemaBase + string.Concat(parts[2..].SelectMany(part => part.Split('_')).Select(word =>
            char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..]));
    }

    public string Name { get; }

    public string Context { get; }

    public string Entity { get; }

    public string Stream => $"events:{Context}";

    public string Source => $"/chat-core/{Context}";

    public string DataSchema { get; }

    public static EventType Parse(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var parts = name.Split('.');
        return parts is ["chatcore", _, _, _, ['v', ..]] && parts.All(part => part.Length > 0)
            ? new EventType(name, parts)
            : throw new ArgumentException($"'{name}' is not an event type.", nameof(name));
    }
}
