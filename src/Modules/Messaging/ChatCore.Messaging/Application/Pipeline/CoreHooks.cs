using System.Text.Json;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>Checks type and content with the type registry. Works on input nobody has looked at before.</summary>
internal sealed class ContentHook(MessageTypes types) : IBeforePersistHook
{
    private const int MaxBlocks = 11;

    public int Order => 100;

    public ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
        MessageDraft draft, SendContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Check(draft, context));

    private Result<MessageDraft> Check(MessageDraft draft, SendContext context)
    {
        // The same answer for an unknown type and one the sender may not create.
        if (types.Find(draft.Type) is not { } handler || !handler.AllowedCreators.HasFlag(context.SenderKind))
        {
            return Failure.Invalid("/type", "unsupported_type", "Messages of this type cannot be sent.");
        }

        if (draft.Content.ValueKind != JsonValueKind.Array || draft.Content.GetArrayLength() > MaxBlocks)
        {
            return Failure.Invalid("/content", "invalid", $"The content is a list of at most {MaxBlocks} blocks.");
        }

        try
        {
            // The rest of the pipeline sees only the fields that the type knows. What a client of a newer version sent
            // in addition is dropped here, whatever it is (ADR-0016).
            var content = handler.Validate(draft.Content);
            return content.IsSuccess ? draft with { Content = content.Value } : content.Failure;
        }
        catch (InvalidOperationException)
        {
            // JsonElement refuses to return a string with half of a surrogate pair.
            return Failure.Invalid("/content", "invalid_value", "The content contains an invalid value.");
        }
    }
}

/// <summary>Generates the mandatory plain text of the message (ADR-0015).</summary>
internal sealed class FallbackHook(MessageTypes types) : IBeforePersistHook
{
    public int Order => 900;

    public ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
        MessageDraft draft, SendContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult<Result<MessageDraft>>(
            draft with { Fallback = types.Find(draft.Type)!.BuildFallback(draft.Content) });
}
