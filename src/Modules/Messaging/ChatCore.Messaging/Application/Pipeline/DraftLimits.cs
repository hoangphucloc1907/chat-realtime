using System.Text;
using System.Text.Json;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// The limits the database enforces (BR-009, ADR-0015). Applied to the draft that leaves the last hook, whoever wrote its
/// parts, so that a violation is an answer to the client and not an error in the transaction.
/// </summary>
internal static class DraftLimits
{
    private const int MaxContentBytes = 16 * 1024;
    private const int MaxMetadataBytes = 4 * 1024;
    private const int MaxFallbackLength = 1000;

    public static Result<MessageDraft> Apply(MessageDraft draft)
    {
        if (JsonbText.FindUnstorable(draft.Content, "/content") is { } field)
        {
            return Failure.Invalid(field, "invalid_value", "The value cannot be stored.");
        }

        if (JsonbText.SizeOf(draft.Content) > MaxContentBytes)
        {
            return Failure.Invalid("/content", "too_large", "The content is larger than 16 KiB as JSON.");
        }

        if (draft.Metadata.ValueKind != JsonValueKind.Object || JsonbText.FindUnstorable(draft.Metadata, "") is not null)
        {
            return Failure.Invalid("/metadata", "invalid_value", "The metadata is not an object that can be stored.");
        }

        return JsonbText.SizeOf(draft.Metadata) > MaxMetadataBytes
            ? Failure.Invalid("/metadata", "too_large", "The metadata is larger than 4 KiB as JSON.")
            : draft with { Fallback = Cut(draft.Fallback) };
    }

    /// <summary>Whole code points, as PostgreSQL counts them, without the character it cannot store.</summary>
    private static string Cut(string text)
    {
        var result = new StringBuilder();
        foreach (var rune in text.EnumerateRunes().Where(rune => rune.Value != 0).Take(MaxFallbackLength))
        {
            result.Append(rune);
        }

        return result.ToString();
    }
}
