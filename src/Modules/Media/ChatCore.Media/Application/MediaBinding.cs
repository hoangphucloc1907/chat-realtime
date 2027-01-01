using System.Text.Json;
using ChatCore.Identity.Contracts;
using ChatCore.Media.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Events;

namespace ChatCore.Media.Application;

/// <summary>
/// The consumer media-binding (events-catalog §3, RV-008): a file belongs to the message that was stored with it, and a
/// profile picture to the person who has chosen it. The two modules share no transaction, so this happens a moment later.
/// </summary>
internal sealed class MediaBinding(IBindingStore store, IAttachmentReferences references, IUserDirectory directory)
    : IEventConsumer<MessageCreatedV1>, IEventConsumer<UserProfileUpdatedV1>
{
    public const string Name = "media-binding";
    private const string AvatarField = "avatar";

    public async Task HandleAsync(CloudEvent<MessageCreatedV1> received, CancellationToken cancellationToken)
    {
        var message = received.Data;
        // From the content: attachment_ids is always empty, because the send pipeline does not know the types (NFR-041).
        if (message.Content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var block in message.Content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var type) && type.ValueEquals("attachment")
                && block.GetProperty("attachment_id").TryGetGuid(out var id))
            {
                // Events come in any order. The first message has the file, as for whoever asks before this (FileRights).
                if ((await references.FindAsync([id], cancellationToken)).TryGetValue(id, out var first)
                    && first != new MessagePlace(message.ConversationId, message.Seq))
                {
                    await store.BindAsync(
                        id, received.WorkspaceId ?? Guid.Empty, message.SenderId, (first.ConversationId, first.Seq), null, cancellationToken);
                }

                var known = block.TryGetProperty("info", out var info) ? info.GetProperty("status").GetString() : null;
                await store.BindAsync(
                    id,
                    received.WorkspaceId ?? Guid.Empty,
                    message.SenderId,
                    (message.ConversationId, message.Seq),
                    known,
                    cancellationToken);
            }
        }
    }

    /// <summary>The picture is read anew, so it does not matter in which order the events come.</summary>
    public async Task HandleAsync(CloudEvent<UserProfileUpdatedV1> received, CancellationToken cancellationToken)
    {
        var person = received.Data.UserId;
        if (received.Data.Changed.Contains(AvatarField) && received.WorkspaceId is { } workspace
            && (await directory.FindAsync(workspace, [person], cancellationToken)).TryGetValue(person, out var entry))
        {
            await store.BindAvatarAsync(person, entry.User.AvatarAttachmentId, cancellationToken);
        }
    }
}
