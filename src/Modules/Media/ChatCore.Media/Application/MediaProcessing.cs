using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Events;
using Microsoft.Extensions.Logging;

namespace ChatCore.Media.Application;

/// <summary>
/// The consumer media-processing (events-catalog §3, flow F09): scans a file, and writes a picture anew without its
/// metadata. The keys of the copies follow from the attachment, so a repetition, also in another worker or after a crash,
/// writes the same objects again and leaves none behind that nobody knows of.
/// </summary>
/// <remarks>
/// GIFs have a consumer of their own. Writing one takes many times as long as any other picture, so somebody who sends many
/// of them would hold up the pictures of everybody else.
/// </remarks>
internal sealed partial class MediaProcessing(
    bool isForGifs,
    IProcessingStore store,
    IProcessedFiles files,
    IImageProcessor images,
    IMalwareScanner scanner,
    MediaMetrics metrics,
    TimeProvider time,
    ILogger<MediaProcessing> logger) : IEventConsumer<AttachmentUploadedV1>
{
    public const string Name = "media-processing";
    public const string NameForGifs = "media-processing-gif";
    private const string Gif = "image/gif";

    // A picture that was too slow once may have met a busy computer. Each attempt costs up to 24 s, so not often.
    private const int MaxTimeouts = 3;

    public async Task HandleAsync(CloudEvent<AttachmentUploadedV1> received, CancellationToken cancellationToken)
    {
        if (received.Data.DetectedMime == Gif != isForGifs
            || await store.FindAsync(received.Data.AttachmentId, cancellationToken)
                is not { Status: AttachmentStatus.Uploaded } attachment)
        {
            return; // For the other consumer, done already, or deleted.
        }

        var started = time.GetTimestamp();
        var scan = await scanner.ScanAsync(attachment.ObjectKey, cancellationToken);
        var (isMine, result) = scan == ScanStatus.Infected
                ? (await store.RejectAsync(attachment.Id, RejectReason.Infected, scan, cancellationToken), RejectReason.Infected)
            : FileTypes.IsImage(attachment.Mime) ? await ProcessAsync(attachment, scan, cancellationToken)
            : (await store.MarkReadyAsync(attachment.Id, copy: null, scan, cancellationToken), "ready");
        if (isMine)
        {
            metrics.CountProcessed(result, time.GetElapsedTime(started));
            LogProcessed(logger, attachment.Id, result);
        }
    }

    private async Task<(bool IsMine, string Result)> ProcessAsync(
        Attachment attachment, string scan, CancellationToken cancellationToken)
    {
        var file = await files.ReadUploadAsync(attachment.ObjectKey, cancellationToken);
        if (file is null && await store.FindAsync(attachment.Id, cancellationToken) is not { Status: AttachmentStatus.Uploaded })
        {
            return (false, ""); // Another worker was faster, and the upload is deleted already.
        }

        var (image, reason) = file is null
            ? new ImageResult(null, RejectReason.Unreadable)
            : await images.ProcessAsync(file, attachment.Mime, ThumbnailSize.For(attachment.Purpose), cancellationToken);
        var (key, thumbnailKey) = (
            ObjectKeys.Processed(attachment.WorkspaceId, attachment.Id),
            ObjectKeys.Thumbnail(attachment.WorkspaceId, attachment.Id));
        if (image is null)
        {
            if (reason == RejectReason.TooSlow)
            {
                if (await store.CountTimeoutAsync(attachment.Id, cancellationToken) < MaxTimeouts)
                {
                    throw new TimeoutException("The picture was not processed in time."); // The event comes again.
                }

                reason = RejectReason.Unreadable;
            }

            var isRejected = await store.RejectAsync(attachment.Id, reason!, scan, cancellationToken);
            if (isRejected)
            {
                // An earlier attempt may have written them and then failed.
                await files.DeleteAsync(key, cancellationToken);
                await files.DeleteAsync(thumbnailKey, cancellationToken);
            }

            return (isRejected, reason!);
        }

        var copy = new ProcessedCopy(key, thumbnailKey, image.Width, image.Height, image.File.Length);
        await files.WriteAsync(copy.Key, image.File, attachment.Mime, cancellationToken);
        await files.WriteAsync(copy.ThumbnailKey, image.Thumbnail, "image/webp", cancellationToken);
        if (await store.MarkReadyAsync(attachment.Id, copy, scan, cancellationToken))
        {
            return (true, "ready");
        }

        // Another worker has written the same copies, unless the file was deleted meanwhile.
        if (await store.FindAsync(attachment.Id, cancellationToken) is not { Status: AttachmentStatus.Ready })
        {
            await files.DeleteAsync(copy.Key, cancellationToken);
            await files.DeleteAsync(copy.ThumbnailKey, cancellationToken);
        }

        return (false, "");
    }

    [LoggerMessage(LogLevel.Information, "Attachment {AttachmentId} was processed: {ProcessingResult}")]
    private static partial void LogProcessed(ILogger logger, Guid attachmentId, string processingResult);
}
