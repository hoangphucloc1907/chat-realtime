using System.Text.Json;
using ChatCore.Media.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// The types <c>media</c> (a picture) and <c>file</c> (anything else): one file, and a text about it if the sender wants
/// (FR-043, FR-044). Whether the file exists and may be sent is the question of <see cref="AttachmentHook"/>.
/// </summary>
internal sealed class AttachmentMessageHandler(string type) : IMessageTypeHandler
{
    public const string Media = "media";
    public const string File = "file";
    public static readonly AttachmentMessageHandler[] All = [new(Media), new(File)];

    // A caption follows the same rules as a message.
    private static readonly TextMessageHandler _text = new();

    public string Type => type;

    public PrincipalKinds AllowedCreators => PrincipalKinds.User | PrincipalKinds.Bot | PrincipalKinds.Agent;

    public bool IsEditable => false;

    public Result<JsonElement> Validate(JsonElement content)
    {
        Guid? attachment = null;
        JsonElement? caption = null;
        for (var index = 0; index < content.GetArrayLength(); index++)
        {
            var (block, field) = (content[index], $"/content/{index}");
            switch (TypeOf(block))
            {
                case AttachmentBlocks.Type when attachment is not null:
                    // The contract allows more, this server does not yet.
                    return Failure.Invalid(field, "too_many_attachments", "A message has at most one file.");
                case AttachmentBlocks.Type:
                    if (!block.TryGetProperty(AttachmentBlocks.IdField, out var id)
                        || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var attachmentId))
                    {
                        return Failure.Invalid($"{field}/{AttachmentBlocks.IdField}", "invalid_format", "The value must be an ID.");
                    }

                    attachment = attachmentId;
                    break;
                case "text" when caption is not null:
                    return Failure.Invalid(field, "invalid_length", "A file has at most one text.");
                case "text":
                    var text = _text.Validate(JsonSerializer.SerializeToElement(new[] { block }));
                    if (!text.IsSuccess)
                    {
                        return text.Failure with { Field = field + text.Failure.Field?["/content/0".Length..] };
                    }

                    caption = text.Value[0];
                    break;
                default:
                    return Failure.Invalid($"{field}/type", "unsupported_type", "The block type is not known.");
            }
        }

        if (attachment is null)
        {
            return Failure.Invalid("/content", "required", "The message has no file.");
        }

        var file = new { Type = AttachmentBlocks.Type, AttachmentId = attachment };
        return JsonSerializer.SerializeToElement(caption is null ? [file] : new object[] { file, caption }, WireJson.Options);
    }

    /// <summary>After the hook has added what is known about the file. Its name was checked when it was uploaded.</summary>
    public string BuildFallback(JsonElement content)
    {
        var info = content[0].GetProperty(AttachmentBlocks.InfoField).Deserialize<AttachmentInfo>(WireJson.Options)!;
        var what = type == Media ? "[Photo]" : $"[File] {info.Name}";
        return content.GetArrayLength() > 1 ? $"{what} {content[1].GetProperty("text").GetString()}" : what;
    }

    private static string? TypeOf(JsonElement block) =>
        block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var type)
        && type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;
}
