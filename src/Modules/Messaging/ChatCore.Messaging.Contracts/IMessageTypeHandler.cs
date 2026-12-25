using System.Text.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Contracts;

/// <summary>Who may create messages of a type.</summary>
[Flags]
public enum PrincipalKinds
{
    None = 0,
    User = 1,
    System = 2,
    Bot = 4,
    Agent = 8,
}

/// <summary>
/// A message type (extensibility §2.1, ADR-0015). Registering a handler is all it takes to add one: the pipeline, the
/// storage and the fan-out do not know the types (QS-015). A handler does no network I/O and never produces HTML.
/// </summary>
public interface IMessageTypeHandler
{
    /// <summary>The value of <c>type</c>, for example <c>text</c>.</summary>
    string Type { get; }

    PrincipalKinds AllowedCreators { get; }

    bool IsEditable { get; }

    /// <summary>
    /// Checks the content, an array of blocks, against the JSON Schema of the type in contracts/schemas. Returns the
    /// content to store, with the known fields only: unknown ones are neither stored nor forwarded (ADR-0016).
    /// </summary>
    Result<JsonElement> Validate(JsonElement content);

    /// <summary>
    /// The plain text a client shows when it does not know the type. Gets validated content; the pipeline cuts the
    /// result after 1,000 characters.
    /// </summary>
    string BuildFallback(JsonElement content);
}
