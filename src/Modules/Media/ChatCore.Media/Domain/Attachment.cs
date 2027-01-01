namespace ChatCore.Media.Domain;

/// <summary>A file and what is known about it. <paramref name="ObjectKey"/> says where the upload is in the storage.</summary>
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
    string? RejectReason)
{
    public int? Width { get; init; }

    public int? Height { get; init; }

    public string ScanStatus { get; init; } = Domain.ScanStatus.NotScanned;

    public long? ProcessedSizeBytes { get; init; }

    /// <summary>Where the processed copy of a picture is.</summary>
    public string? ProcessedKey { get; init; }

    public string? ThumbnailKey { get; init; }

    public bool HasThumbnail => ThumbnailKey is not null;

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>It belongs to a message, or is the profile picture of somebody.</summary>
    public bool IsBound { get; init; }

    /// <summary>The message it belongs to.</summary>
    public (Guid ConversationId, long Seq)? Place { get; init; }

    public string Mime => DetectedMime ?? DeclaredMime;
}

internal static class AttachmentStatus
{
    public const string Pending = "pending";
    public const string Uploaded = "uploaded";
    public const string Ready = "ready";
    public const string Rejected = "rejected";
    public const string Deleted = "deleted";
}

internal static class AttachmentPurpose
{
    public const string Message = "message";
    public const string Avatar = "avatar";
    public const string GroupAvatar = "group_avatar";
}

/// <summary>Values of <c>AttachmentRejectedV1.reason</c>.</summary>
internal static class RejectReason
{
    public const string NotAllowed = "mime_not_allowed";
    public const string Mismatch = "mime_mismatch";
    public const string Unreadable = "decode_failed";
    public const string TooManyPixels = "too_many_pixels";
    public const string Infected = "infected";

    /// <summary>Not a reason for others: after some attempts it becomes <see cref="Unreadable"/>.</summary>
    public const string TooSlow = "too_slow";

    /// <summary>Found when the upload was reported, so that the answer to the report says it.</summary>
    public static bool IsOfCheck(string? reason) => reason is NotAllowed or Mismatch;
}

internal static class ScanStatus
{
    public const string NotScanned = "not_scanned";
    public const string Infected = "infected";
}

/// <summary>The size of a small copy, in pixels.</summary>
/// <param name="Side">The longest side at most; a smaller picture stays as it is.</param>
/// <param name="IsCover">A square out of the middle, for pictures that are shown as one.</param>
internal readonly record struct ThumbnailSize(int Side, bool IsCover)
{
    // Assumption: twice the 320 px that a bubble has at most, and more than twice the largest profile picture.
    public static ThumbnailSize For(string purpose) =>
        purpose == AttachmentPurpose.Message ? new(640, IsCover: false) : new(256, IsCover: true);
}
