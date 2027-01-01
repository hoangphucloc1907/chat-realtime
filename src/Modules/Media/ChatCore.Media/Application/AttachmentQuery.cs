using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;

namespace ChatCore.Media.Application;

internal sealed class AttachmentQuery(IFileStore files, TimeProvider time) : IAttachmentQuery
{
    public async Task<AvatarState> FindAvatarAsync(Guid attachmentId, Guid ownerId, CancellationToken cancellationToken) =>
        await FindOwnAsync(attachmentId, ownerId, AttachmentPurpose.Avatar, cancellationToken) switch
        {
            null => AvatarState.Unknown,
            { Status: AttachmentStatus.Ready } => AvatarState.Ready,
            { Status: AttachmentStatus.Rejected } => AvatarState.Rejected,
            _ => AvatarState.NotReady,
        };

    public async Task<SendableFile> FindSendableAsync(Guid attachmentId, Guid senderId, CancellationToken cancellationToken) =>
        await FindOwnAsync(attachmentId, senderId, AttachmentPurpose.Message, cancellationToken) switch
        {
            null => new SendableFile(SendableState.Unknown),
            { IsBound: true } => new SendableFile(SendableState.Used),
            { Status: AttachmentStatus.Pending } => new SendableFile(SendableState.NotUploaded),
            { Status: AttachmentStatus.Rejected } => new SendableFile(SendableState.Rejected),
            var file => new SendableFile(SendableState.Sendable, AttachmentInfos.Of(file), FileTypes.IsImage(file.Mime)),
        };

    public async Task<AttachmentInfo> FindOfMessageAsync(
        Guid attachmentId, Guid conversationId, long messageSeq, CancellationToken cancellationToken) =>
        await files.FindAsync([attachmentId], cancellationToken) is [var file] && file.Place == (conversationId, messageSeq)
            ? AttachmentInfos.Of(file)
            : AttachmentInfo.Gone(attachmentId);

    /// <summary>
    /// Null also for one that the cleanup may delete at any moment: it looks whether a message names the file, and one that
    /// is being sent just now is not stored yet.
    /// </summary>
    private async Task<Attachment?> FindOwnAsync(
        Guid attachmentId, Guid ownerId, string purpose, CancellationToken cancellationToken) =>
        await files.FindAsync([attachmentId], cancellationToken) is [var file]
        && file.UploaderId == ownerId && file.Purpose == purpose && file.Status != AttachmentStatus.Deleted
        && (file.IsBound || time.GetUtcNow() - file.CreatedAt < UnattachedFiles.Usable)
            ? file
            : null;
}
