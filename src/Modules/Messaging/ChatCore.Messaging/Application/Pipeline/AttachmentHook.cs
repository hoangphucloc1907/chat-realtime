using ChatCore.Media.Contracts;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Features;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application.Pipeline;

/// <summary>
/// Refuses a file that the sender may not send, before the message is stored (ADR-0012 §5, INV-30), and adds what the
/// others need to show it at once. Somebody else's file gets the same answer as one that does not exist.
/// </summary>
internal sealed class AttachmentHook(IFeatureFlags flags, IAttachmentQuery attachments) : IBeforePersistHook
{
    public const string Flag = "messaging.attachments";
    private const string Field = "/content/0/attachment_id";

    /// <summary>After the content was checked, and before the fallback, which names the file.</summary>
    public int Order => 500;

    public async ValueTask<Result<MessageDraft>> OnBeforePersistAsync(
        MessageDraft draft, SendContext context, CancellationToken cancellationToken)
    {
        if (AttachmentBlocks.Find(draft.Content) is not { } block)
        {
            return draft;
        }

        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.Invalid("/type", "unsupported_type", "Messages of this type cannot be sent.");
        }

        var file = await attachments.FindSendableAsync(
            block.GetProperty(AttachmentBlocks.IdField).GetGuid(), context.Sender.UserId, cancellationToken);
        return file switch
        {
            { State: SendableState.Sendable, Info: { } info } when file.IsImage == (draft.Type == AttachmentMessageHandler.Media) =>
                draft with { Content = AttachmentBlocks.With(draft.Content, info) },
            { State: SendableState.Sendable } =>
                Failure.Invalid("/type", "wrong_type", "A picture is sent as media, any other file as file."),
            { State: SendableState.NotUploaded } => Failure.Invalid(Field, "not_uploaded", "The file has not arrived yet."),
            { State: SendableState.Rejected } => Failure.Invalid(Field, "rejected", "The file could not be read or is too large."),
            { State: SendableState.Used } => Failure.Invalid(Field, "already_used", "The file was sent before."),
            _ => Failure.Invalid(Field, "not_found", "There is no such file."),
        };
    }
}
