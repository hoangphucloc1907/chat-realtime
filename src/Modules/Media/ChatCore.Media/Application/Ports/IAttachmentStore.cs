using ChatCore.Media.Domain;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Results;

namespace ChatCore.Media.Application.Ports;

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
        Attachment attachment, string objectKey, string? detectedMime, string? rejectReason, CancellationToken cancellationToken);
}
