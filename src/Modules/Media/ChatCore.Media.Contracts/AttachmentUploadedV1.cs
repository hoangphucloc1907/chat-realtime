namespace ChatCore.Media.Contracts;

/// <summary>EVT-020: a file was uploaded, and its content is of the declared type.</summary>
public sealed record AttachmentUploadedV1(
    Guid AttachmentId, Guid UploaderId, string Purpose, string DetectedMime, long SizeBytes)
{
    public const string EventType = "chatcore.media.attachment.uploaded.v1";
}

/// <summary>EVT-021: the file can be read now. The place of the message, when it belongs to one already.</summary>
public sealed record AttachmentReadyV1(Guid AttachmentId, Guid? ConversationId, long? MessageSeq)
{
    public const string EventType = "chatcore.media.attachment.ready.v1";
}

/// <summary>EVT-022: the processing has refused the file, and it is deleted.</summary>
public sealed record AttachmentRejectedV1(Guid AttachmentId, string Reason)
{
    public const string EventType = "chatcore.media.attachment.rejected.v1";
}
