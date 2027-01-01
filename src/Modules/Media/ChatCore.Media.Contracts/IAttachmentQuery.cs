using System.Text.Json.Serialization;

namespace ChatCore.Media.Contracts;

/// <summary>AttachmentInfo in message.schema.json: what whoever may read the message learns about its file.</summary>
/// <remarks>Of a file that is gone only the ID and the status are left.</remarks>
public sealed record AttachmentInfo(
    Guid Id,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mime = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SizeBytes = null,
    int? Width = null,
    int? Height = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScanStatus = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? HasThumbnail = null)
{
    public static AttachmentInfo Gone(Guid id) => new(id, "deleted");
}

/// <summary>The only way for other modules to learn something about files (ADR-0002).</summary>
public interface IAttachmentQuery
{
    /// <summary>
    /// Whether this person may use the file as their profile picture (FR-006). The state can change right after the answer.
    /// </summary>
    Task<AvatarState> FindAvatarAsync(Guid attachmentId, Guid ownerId, CancellationToken cancellationToken);

    /// <summary>Whether this person may send the file in a message now, and what others will learn about it (FR-043, FR-044).</summary>
    Task<SendableFile> FindSendableAsync(Guid attachmentId, Guid senderId, CancellationToken cancellationToken);

    /// <summary>
    /// The file as it is now, for the message at this place. Gone when it was deleted, or belongs to another message
    /// (INV-30).
    /// </summary>
    Task<AttachmentInfo> FindOfMessageAsync(
        Guid attachmentId, Guid conversationId, long messageSeq, CancellationToken cancellationToken);
}

public enum AvatarState
{
    /// <summary>There is no such file, or it belongs to somebody else or was uploaded for something else.</summary>
    Unknown,

    /// <summary>It is still being processed.</summary>
    NotReady,

    /// <summary>The processing has refused it.</summary>
    Rejected,

    Ready,
}

public enum SendableState
{
    /// <summary>There is no such file, or it belongs to somebody else, was uploaded for something else, or is gone.</summary>
    Unknown,

    /// <summary>The upload has not been reported yet.</summary>
    NotUploaded,

    /// <summary>The processing has refused it.</summary>
    Rejected,

    /// <summary>It was sent before.</summary>
    Used,

    Sendable,
}

/// <param name="State">Whether it can be sent.</param>
/// <param name="Info">Only when it can.</param>
/// <param name="IsImage">Decides which type of message it belongs into.</param>
public sealed record SendableFile(SendableState State, AttachmentInfo? Info = null, bool IsImage = false);
