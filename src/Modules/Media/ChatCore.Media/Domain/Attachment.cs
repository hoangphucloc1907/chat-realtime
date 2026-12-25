namespace ChatCore.Media.Domain;

/// <summary>A file and what is known about it. <paramref name="ObjectKey"/> says where it is in the storage.</summary>
internal sealed record Attachment(
    Guid Id,
    Guid WorkspaceId,
    Guid UploaderId,
    string Purpose,
    string Status,
    string Name,
    string DeclaredMime,
    string? DetectedMime,
    long SizeBytes,
    string ObjectKey,
    string? RejectReason);

internal static class AttachmentStatus
{
    public const string Pending = "pending";
    public const string Uploaded = "uploaded";
    public const string Rejected = "rejected";
    public const string Deleted = "deleted";
}

/// <summary>Values of <c>AttachmentRejectedV1.reason</c>.</summary>
internal static class RejectReason
{
    public const string NotAllowed = "mime_not_allowed";
    public const string Mismatch = "mime_mismatch";
}
