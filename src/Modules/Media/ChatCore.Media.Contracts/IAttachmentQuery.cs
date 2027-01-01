namespace ChatCore.Media.Contracts;

/// <summary>The only way for other modules to learn something about files (ADR-0002). Only in the api.</summary>
public interface IAttachmentQuery
{
    /// <summary>
    /// Whether this person may use the file as their profile picture (FR-006). The state can change right after the answer.
    /// </summary>
    Task<AvatarState> FindAvatarAsync(Guid attachmentId, Guid ownerId, CancellationToken cancellationToken);
}

public enum AvatarState
{
    /// <summary>There is no such file, or it belongs to somebody else, was uploaded for something else.</summary>
    Unknown,

    /// <summary>It is still being processed.</summary>
    NotReady,

    /// <summary>The processing has refused it.</summary>
    Rejected,

    Ready,
}
