using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;

namespace ChatCore.Media.Application;

internal static class AttachmentInfos
{
    public static AttachmentInfo Of(Attachment attachment) => attachment.Status == AttachmentStatus.Deleted
        ? AttachmentInfo.Gone(attachment.Id)
        : new AttachmentInfo(
            attachment.Id,
            attachment.Status,
            attachment.Name,
            attachment.Mime,
            attachment.ProcessedSizeBytes ?? attachment.SizeBytes, // What somebody would download.
            attachment.Width,
            attachment.Height,
            attachment.ScanStatus,
            attachment.HasThumbnail);
}
