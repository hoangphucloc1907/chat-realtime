using ChatCore.Media.Application.Ports;
using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using ChatCore.Platform.Features;
using ChatCore.Platform.Idempotency;
using ChatCore.Platform.Identity;
using ChatCore.Platform.RateLimiting;
using ChatCore.Platform.Results;

namespace ChatCore.Media.Application;

/// <summary>The request as the client sent it, not validated yet.</summary>
internal sealed record CreateAttachmentCommand(
    Caller Uploader, string? Name, long? SizeBytes, string? Mime, string? Purpose, string? IdempotencyKey);

internal sealed record UploadView(string Url, IReadOnlyDictionary<string, string> Fields, DateTime ExpiresAt);

internal sealed record CreatedAttachment(AttachmentInfo Attachment, UploadView Upload);

/// <summary>Step 1 of an upload (flow F09): the client gets a form and sends the file directly to the storage.</summary>
internal sealed class CreateAttachmentHandler(
    IFeatureFlags flags,
    IAttachmentStore store,
    IObjectStorage storage,
    IRateLimiter limiter,
    MediaMetrics metrics,
    TimeProvider time)
{
    public const string Route = "/v1/attachments";
    public const string Flag = "media.uploads";
    private const int MaxNameLength = 255;
    private static readonly TimeSpan _formLifetime = TimeSpan.FromMinutes(10); // ADR-0012 §1.
    private static readonly string[] _purposes = ["message", "avatar", "group_avatar"];

    public async Task<Result<CreatedAttachment>> HandleAsync(
        CreateAttachmentCommand command, CancellationToken cancellationToken)
    {
        if (!await flags.IsEnabledAsync(Flag, cancellationToken))
        {
            return Failure.NotFound;
        }

        var checkedMime = Validate(command);
        if (!checkedMime.IsSuccess)
        {
            metrics.CountUpload("refused");
            return checkedMime.Failure;
        }

        var (uploader, mime) = (command.Uploader, checkedMime.Value);
        IdempotentRequest? request = null;
        if (command.IdempotencyKey is not null)
        {
            var identified = IdempotentRequest.Create(
                uploader.UserId,
                command.IdempotencyKey,
                $"POST {Route}",
                new { command.Name, command.SizeBytes, Mime = mime, command.Purpose });
            if (!identified.IsSuccess)
            {
                return identified.Failure;
            }

            request = identified.Value;
            // Before the limit: a repeated request gets its answer whatever has changed since then.
            var earlier = await store.FindEarlierAsync(request, cancellationToken);
            if (!earlier.IsSuccess)
            {
                return earlier.Failure;
            }

            if (earlier.Value is { } known)
            {
                return ToAnswer(known);
            }
        }

        var decision = await limiter.AcquireAsync(
            [RateLimitKey.For(RateLimitScope.UploadPerUser, uploader.UserId)], cancellationToken);
        if (!decision.IsAllowed)
        {
            return Failure.RateLimited(decision.RetryAfter);
        }

        var created = await store.CreateAsync(
            new Attachment(
                UuidV7.Create(time),
                uploader.WorkspaceId,
                uploader.UserId,
                command.Purpose!,
                AttachmentStatus.Pending,
                command.Name!,
                mime,
                DetectedMime: null,
                command.SizeBytes!.Value,
                ObjectKeys.Incoming(uploader.WorkspaceId),
                RejectReason: null),
            request,
            cancellationToken);
        if (!created.IsSuccess)
        {
            return created.Failure;
        }

        metrics.CountUpload("requested");
        return ToAnswer(created.Value);
    }

    /// <summary>With a new form each time: the one of an earlier answer may have expired.</summary>
    private CreatedAttachment ToAnswer(Attachment attachment)
    {
        var expiresAt = time.GetUtcNow() + _formLifetime;
        // Once the file is checked, no form may name its key any more.
        var key = attachment.Status == AttachmentStatus.Pending
            ? attachment.ObjectKey
            : ObjectKeys.AfterCheck(attachment.WorkspaceId, attachment.Id);
        var form = storage.CreateUploadForm(key, attachment.SizeBytes, expiresAt);
        return new CreatedAttachment(
            AttachmentInfos.Of(attachment), new UploadView(form.Url, form.Fields, expiresAt.UtcDateTime));
    }

    /// <summary>The allowed type that was declared.</summary>
    private static Result<string> Validate(CreateAttachmentCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.Name))
        {
            return Failure.Required("/name");
        }

        if (command.Name.EnumerateRunes().Count() > MaxNameLength)
        {
            return Failure.Invalid("/name", "too_long", $"The name is longer than {MaxNameLength} characters.");
        }

        // The direction characters can make "gnp.exe" look like "exe.png" for whoever downloads it (TH-06).
        if (command.Name.Any(character => char.IsControl(character) || character is '\u061C' or '\u200E' or '\u200F'
            or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))
        {
            return Failure.Invalid("/name", "invalid_format", "The name contains a control character.");
        }

        if (command.SizeBytes is not { } size)
        {
            return Failure.Required("/size_bytes");
        }

        if (size < 1)
        {
            return Failure.Invalid("/size_bytes", "out_of_range", "The file is empty.");
        }

        if (size > FileTypes.MaxBytes)
        {
            return new Failure(FailureKind.TooLarge, "attachment.too_large", $"A file has at most {FileTypes.MaxBytes} bytes.");
        }

        if (command.Purpose is null)
        {
            return Failure.Required("/purpose");
        }

        if (!_purposes.Contains(command.Purpose))
        {
            return Failure.Invalid("/purpose", "unknown", "The purpose is message, avatar or group_avatar.");
        }

        if (command.Mime is null)
        {
            return Failure.Required("/mime");
        }

        return FileTypes.FindAllowed(command.Mime) is { } mime && (command.Purpose == "message" || FileTypes.IsImage(mime))
            ? mime
            : CompleteAttachmentHandler.NotAllowed;
    }
}
