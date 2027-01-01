using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Application;

internal sealed record CompleteAttachmentCommand(Caller Uploader, Guid AttachmentId);

/// <summary>
/// Step 3 of an upload (flow F09, INV-32). The form of the client works until it expires, so the client could replace the
/// file after it was checked. Therefore the file is copied first, to a key that no form names, and only the copy is checked
/// and kept.
/// </summary>
internal sealed partial class CompleteAttachmentHandler(
    IFeatureFlags flags,
    IAttachmentStore store,
    IObjectStorage storage,
    MediaMetrics metrics,
    ILogger<CompleteAttachmentHandler> logger)
{
    private static readonly Failure _notUploaded =
        new(FailureKind.RuleViolation, "attachment.not_uploaded", "The file has not arrived in the storage.");

    private static readonly Failure _mismatch =
        new(FailureKind.UnsupportedType, "attachment.type_mismatch", "The content is not of the declared type.");

    private static readonly Failure _unavailable =
        new(FailureKind.Unavailable, "attachment.storage_unavailable", "The storage does not answer.");

    // Metadata in a JPEG comes in segments of at most 64 KB; a preview and a colour profile need a few of them.
    private const int MaxHeaderReads = 32;

    public static Failure NotAllowed { get; } =
        new(FailureKind.UnsupportedType, "attachment.type_not_allowed", "Files of this type are not allowed.");

    public async Task<Result<AttachmentInfo>> HandleAsync(
        CompleteAttachmentCommand command, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(CreateAttachmentHandler.Flag, cancellationToken)
            || await FindAsync(command, cancellationToken) is not { } attachment)
        {
            return Failure.NotFound;
        }

        if (attachment.Status != AttachmentStatus.Pending)
        {
            return ToAnswer(attachment);
        }

        var copy = ObjectKeys.Checked(attachment.WorkspaceId);
        var mayBeKept = false;
        try
        {
            if (await storage.CopyAsync(attachment.ObjectKey, copy, cancellationToken) is not { } size)
            {
                // Or the same report is being handled, and that one has just moved the file away.
                var now = await FindAsync(command, cancellationToken);
                return now is null or { Status: AttachmentStatus.Pending } ? _notUploaded : ToAnswer(now);
            }

            var detected = await DetectAsync(copy, size, cancellationToken);
            // The storage accepts only the declared size; this is for one that does not.
            var reason = detected is null ? RejectReason.NotAllowed
                : size != attachment.SizeBytes || !FileTypes.IsAs(attachment.DeclaredMime, detected) ? RejectReason.Mismatch
                : null;
            var mime = reason is null ? attachment.DeclaredMime : detected;
            var file = reason is null
                ? new CheckedFile(copy, mime, null, await ReadSizeAsync(copy, attachment.DeclaredMime, size, cancellationToken))
                : new CheckedFile(attachment.ObjectKey, mime, reason, null);
            // From here on it may be stored even when the answer of the database is lost.
            mayBeKept = reason is null;
            var isMine = await store.CompleteAsync(attachment, file, cancellationToken);
            mayBeKept &= isMine;
            if (isMine)
            {
                metrics.CountUpload(reason is null ? "uploaded" : "rejected");
                await DeleteAsync(attachment.ObjectKey);
            }
        }
        catch (ObjectStorageException exception)
        {
            LogUnavailable(logger, attachment.Id, exception);
            return _unavailable;
        }
        finally
        {
            if (!mayBeKept)
            {
                await DeleteAsync(copy);
            }
        }

        return await FindAsync(command, cancellationToken) is { } completed ? ToAnswer(completed) : Failure.NotFound;
    }

    private Task<Attachment?> FindAsync(CompleteAttachmentCommand command, CancellationToken cancellationToken) =>
        store.FindAsync(command.AttachmentId, command.Uploader.UserId, command.Uploader.WorkspaceId, cancellationToken);

    /// <summary>The same for every report about a file that was checked before.</summary>
    private static Result<AttachmentInfo> ToAnswer(Attachment attachment) => attachment switch
    {
        { Status: AttachmentStatus.Deleted } => Failure.NotFound,
        { Status: AttachmentStatus.Rejected, RejectReason: RejectReason.Mismatch } => _mismatch,
        { Status: AttachmentStatus.Rejected } when RejectReason.IsOfCheck(attachment.RejectReason) => NotAllowed,
        // Also one that the processing has refused since: the report itself was fine.
        _ => AttachmentInfos.Of(attachment),
    };

    private async Task<string?> DetectAsync(string key, long size, CancellationToken cancellationToken)
    {
        var head = await storage.ReadAsync(key, 0, FileTypes.HeadBytes, cancellationToken);
        if (!FileTypes.IsZip(head))
        {
            return FileTypes.Detect(head);
        }

        var length = (int)Math.Min(size, ZipDirectory.MaxEndBytes);
        var end = await storage.ReadAsync(key, size - length, length, cancellationToken);
        return ZipDirectory.Find(end, size) switch
        {
            null => null, // Not a complete archive.
            { Length: 0 } => FileTypes.Zip,
            { } directory => FileTypes.DetectArchive(
                await storage.ReadAsync(key, directory.Offset, directory.Length, cancellationToken), directory.IsCut),
        };
    }

    /// <summary>
    /// Clients show the place for a picture before it is processed, and need its size for that. Reads only the parts of the
    /// file that say it, and not for ever: the processing finds it out as well.
    /// </summary>
    private async Task<(int Width, int Height)?> ReadSizeAsync(
        string key, string mime, long fileSize, CancellationToken cancellationToken)
    {
        if (!FileTypes.IsImage(mime))
        {
            return null;
        }

        var header = new ImageHeader(mime);
        for (var reads = 0; reads < MaxHeaderReads && header.Next is { } position && position < fileSize; reads++)
        {
            var length = (int)Math.Min(ImageHeader.PartBytes, fileSize - position);
            header.Read(await storage.ReadAsync(key, position, length, cancellationToken));
        }

        return header.Size;
    }

    /// <summary>
    /// What stays behind is only space: nothing refers to it, and STORY-0703 cleans up. Not with the token of the request,
    /// which may have ended.
    /// </summary>
    private async Task DeleteAsync(string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (ObjectStorageException exception)
        {
            LogNotDeleted(logger, exception);
        }
    }

    [LoggerMessage(LogLevel.Warning, "The storage did not answer while attachment {AttachmentId} was checked")]
    private static partial void LogUnavailable(ILogger logger, Guid attachmentId, Exception exception);

    [LoggerMessage(LogLevel.Warning, "An object that is not needed any more was not deleted")]
    private static partial void LogNotDeleted(ILogger logger, Exception exception);
}
