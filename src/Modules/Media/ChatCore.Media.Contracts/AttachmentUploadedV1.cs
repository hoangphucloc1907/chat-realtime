namespace ChatCore.Media.Contracts;

/// <summary>EVT-020: a file was uploaded, and its content is of the declared type.</summary>
public sealed record AttachmentUploadedV1(
    Guid AttachmentId, Guid UploaderId, string Purpose, string DetectedMime, long SizeBytes)
{
    public const string EventType = "chatcore.media.attachment.uploaded.v1";
}
