using ChatCore.Media.Domain;

namespace ChatCore.Media.Application;

/// <summary>AttachmentInfo in message.schema.json.</summary>
internal sealed record AttachmentView(
    Guid Id,
    string Status,
    string Name,
    string Mime,
    long SizeBytes,
    int? Width,
    int? Height,
    string ScanStatus,
    bool HasThumbnail)
{
    public static AttachmentView From(Attachment attachment) => new(
        attachment.Id,
        attachment.Status,
        attachment.Name,
        attachment.Mime,
        attachment.SizeBytes,
        attachment.Width,
        attachment.Height,
        attachment.ScanStatus,
        attachment.HasThumbnail);
}
