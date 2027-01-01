using ChatCore.Identity.Contracts;
using ChatCore.Media.Application.Ports;
using ChatCore.Media.Domain;
using ChatCore.Messaging.Contracts;
using ChatCore.Platform.Identity;

namespace ChatCore.Media.Application;

/// <summary>
/// Who may read which file (INV-31): whoever may read its message, and for a profile picture whoever may see the person.
/// What belongs to nothing yet, only the uploader.
/// </summary>
internal sealed class FileRights(
    IFileStore files, IMessageAccess messages, IAttachmentReferences references, IUserDirectory directory)
{
    /// <summary>Those of these files that the person may read now. Whatever is missing looks as if it did not exist.</summary>
    public async Task<IReadOnlyList<Attachment>> FindReadableAsync(
        Caller reader, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var found = (await files.FindAsync(ids, cancellationToken))
            .Where(file => file.WorkspaceId == reader.WorkspaceId && file.Status != AttachmentStatus.Deleted).ToList();
        var places = await FindPlacesAsync(reader, found, cancellationToken);
        var readable = await messages.FindReadableAsync(reader, [.. places.Values.Distinct()], cancellationToken);
        var pictures = found.Where(file => file.Purpose == AttachmentPurpose.Avatar).ToList();
        var shown = await FindShownAsync(reader, pictures, cancellationToken);
        return [.. found.Where(file =>
            places.TryGetValue(file.Id, out var place) ? readable.Contains(place)
                : shown.Contains(file.Id) || file.UploaderId == reader.UserId)];
    }

    /// <summary>
    /// The messages that the files belong to. Binding them takes a moment (RV-008), and a recipient who is fast asks
    /// before that; so for a file of somebody else that has none yet, the messages are asked.
    /// </summary>
    private async Task<Dictionary<Guid, MessagePlace>> FindPlacesAsync(
        Caller reader, List<Attachment> found, CancellationToken cancellationToken)
    {
        var places = found.Where(file => file.Place is not null).ToDictionary(
            file => file.Id, file => new MessagePlace(file.Place!.Value.ConversationId, file.Place.Value.Seq));
        var unbound = found
            .Where(file => file.Place is null && file.Purpose == AttachmentPurpose.Message && file.UploaderId != reader.UserId)
            .Select(file => file.Id).ToList();
        foreach (var (id, place) in await references.FindAsync(unbound, cancellationToken))
        {
            places[id] = place;
        }

        return places;
    }

    /// <summary>
    /// Profile pictures that this person may see, which is the one place that decides it (also for blocking, STORY-0901).
    /// Whoever shares a conversation with somebody or finds them by their exact username may see their current picture.
    /// Everybody in the workspace can find everybody in this way, and only they get to know the ID of the picture; so what
    /// has to be checked is that it is the current one. An earlier picture is not shown any more.
    /// </summary>
    private async Task<HashSet<Guid>> FindShownAsync(
        Caller reader, List<Attachment> pictures, CancellationToken cancellationToken)
    {
        if (pictures.Count == 0)
        {
            return [];
        }

        var owners = await directory.FindAsync(
            reader.WorkspaceId, [.. pictures.Select(file => file.UploaderId).Distinct()], cancellationToken);
        return [.. pictures
            .Where(file => owners.TryGetValue(file.UploaderId, out var owner) && owner.User.AvatarAttachmentId == file.Id)
            .Select(file => file.Id)];
    }
}
