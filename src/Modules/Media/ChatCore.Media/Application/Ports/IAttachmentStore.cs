using ChatCore.Media.Domain;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Results;

namespace ChatCore.Media.Application.Ports;

/// <summary>What the check of an uploaded file has found.</summary>
/// <param name="ObjectKey">Where the file is now.</param>
/// <param name="DetectedMime">Null when it is none of the known types.</param>
/// <param name="RejectReason">Null when it is accepted.</param>
/// <param name="Size">Of a picture, as far as its head says so.</param>
internal sealed record CheckedFile(
    string ObjectKey, string? DetectedMime, string? RejectReason, (int Width, int Height)? Size);

internal interface IAttachmentStore
{
    /// <summary>
    /// Stores a new attachment, or finds the one that the same request has created before.
    /// </summary>
    Task<Result<Attachment>> CreateAsync(
        Attachment attachment, IdempotentRequest? request, CancellationToken cancellationToken);

    /// <summary>The attachment of an earlier request with this key; null when there is none.</summary>
    Task<Result<Attachment?>> FindEarlierAsync(IdempotentRequest request, CancellationToken cancellationToken);

    /// <summary>Null when it does not exist or somebody else has uploaded it.</summary>
    Task<Attachment?> FindAsync(Guid id, Guid uploaderId, Guid workspaceId, CancellationToken cancellationToken);

    /// <summary>
    /// From pending to uploaded, with the event, or to rejected when there is a reason. False when it is no longer pending:
    /// the same report has been handled meanwhile.
    /// </summary>
    Task<bool> CompleteAsync(
        Attachment attachment, CheckedFile file, CancellationToken cancellationToken);
}
