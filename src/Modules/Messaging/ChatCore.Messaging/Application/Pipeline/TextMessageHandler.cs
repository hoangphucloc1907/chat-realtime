using System.Text.Json;
using System.Text.Json.Serialization;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>The type <c>text</c>: one block of plain text (TextBlock in message.schema.json).</summary>
internal sealed class TextMessageHandler : IMessageTypeHandler
{
    private const int MaxTextLength = 4000;
    private const int MaxMentions = 50;

    public string Type => "text";

    public PrincipalKinds AllowedCreators => PrincipalKinds.User | PrincipalKinds.Bot | PrincipalKinds.Agent;

    public bool IsEditable => true;

    public Result<JsonElement> Validate(JsonElement content)
    {
        if (content.GetArrayLength() != 1)
        {
            return Failure.Invalid("/content", "invalid_length", "A text message has exactly one block.");
        }

        var block = content[0];
        if (block.ValueKind != JsonValueKind.Object
            || !block.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() != "text")
        {
            return Failure.Invalid("/content/0/type", "unsupported_type", "The block type is not known.");
        }

        const string TextField = "/content/0/text";
        if (!block.TryGetProperty("text", out var textValue)
            || textValue.ValueKind != JsonValueKind.String
            || textValue.GetString() is not { Length: > 0 } text)
        {
            return Failure.Invalid(TextField, "required", "The text is missing or empty.");
        }

        // BR-009 counts Unicode code points, so an emoji is one character.
        if (text.EnumerateRunes().Count() > MaxTextLength)
        {
            return Failure.Invalid(TextField, "too_long", $"The text is longer than {MaxTextLength} characters.");
        }

        var mentions = ReadMentions(block, text.Length);
        return mentions.IsSuccess
            ? JsonSerializer.SerializeToElement(
                new[] { new TextBlock("text", text, mentions.Value.Count > 0 ? mentions.Value : null) }, WireJson.Options)
            : mentions.Failure;
    }

    public string BuildFallback(JsonElement content) => content[0].GetProperty("text").GetString()!;

    private static Result<List<Mention>> ReadMentions(JsonElement block, int textLength)
    {
        const string Field = "/content/0/mentions";
        var mentions = new List<Mention>();
        if (!block.TryGetProperty("mentions", out var list) || list.ValueKind == JsonValueKind.Null)
        {
            return mentions;
        }

        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxMentions)
        {
            return Failure.Invalid(Field, "invalid_length", $"Mentions are a list of at most {MaxMentions}.");
        }

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("user_id", out var user)
                || user.ValueKind != JsonValueKind.String
                || !user.TryGetGuid(out var userId)
                || !TryReadInteger(item, "start", out var start)
                || !TryReadInteger(item, "length", out var length)
                || start < 0
                || length < 1
                || start > textLength - length)
            {
                return Failure.Invalid(
                    $"{Field}/{mentions.Count}", "invalid", "A mention has a user_id and a range inside the text.");
            }

            mentions.Add(new Mention(userId, start, length));
        }

        return mentions;
    }

    private static bool TryReadInteger(JsonElement item, string name, out int value)
    {
        value = 0;
        return item.TryGetProperty(name, out var number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetInt32(out value);
    }

    private sealed record TextBlock(
        string Type,
        string Text,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Mention>? Mentions);

    private sealed record Mention(Guid UserId, int Start, int Length);
}
