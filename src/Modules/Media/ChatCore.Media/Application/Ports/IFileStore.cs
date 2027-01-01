using ChatCore.Media.Domain;

namespace ChatCore.Media.Application.Ports;

/// <summary>Files by their IDs, whoever asks. Whether they may be shown is the question of <see cref="FileRights"/>.</summary>
internal interface IFileStore
{
    Task<IReadOnlyList<Attachment>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);
}

/// <summary>Brings files together with what they belong to, and finds those that belong to nothing.</summary>
internal interface IBindingStore
{
    /// <summary>
    /// The file belongs to this message from now on, unless it belongs to another one or is gone (INV-30). Writes the event
    /// for the message when its file is not as the message says.
    /// </summary>
    /// <param name="attachmentId">The file.</param>
    /// <param name="workspaceId">Of the message.</param>
    /// <param name="senderId">Of the message; only an own file can be attached.</param>
    /// <param name="place">Of the message.</param>
    /// <param name="knownStatus">The status in the message; null when that is not known.</param>
    /// <param name="cancellationToken">Ends the work.</param>
    Task BindAsync(
        Guid attachmentId,
        Guid workspaceId,
        Guid senderId,
        (Guid ConversationId, long Seq) place,
        string? knownStatus,
        CancellationToken cancellationToken);

    /// <summary>The current profile picture of a person, or none. All others of theirs belong to nothing any more.</summary>
    Task BindAvatarAsync(Guid ownerId, Guid? currentId, CancellationToken cancellationToken);

    /// <summary>The oldest files that belong to nothing and were created before this time.</summary>
    Task<IReadOnlyList<Attachment>> FindUnattachedAsync(
        DateTimeOffset createdBefore, int count, CancellationToken cancellationToken);

    /// <summary>Marks them as deleted, except those that belong to something by now. Returns how many.</summary>
    Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);
}
